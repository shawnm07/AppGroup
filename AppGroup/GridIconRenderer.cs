// Fork addition: draws a group's grid icon so it stays sharp and fills the icon.
//
// Each app comes from its full-size shell icon rather than a stored 64 px copy, with its transparent margin
// trimmed so it fills its cell. Every size in the .ico is drawn for that size, from the app's own icon at that
// size, instead of shrinking one 256 px image: at taskbar size each app is only about 23 px across.
//
//   AppGroup.exe --regen-grid-icons   redraws the grid icons of all existing groups
#nullable disable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AppGroup {
    internal static class GridIconRenderer {
        public sealed record Member(string FilePath, string IconPath);

        const double GapFraction = 0.05;
        const int FullSize = 256;
        static readonly int[] Sizes = { 16, 20, 24, 28, 32, 36, 40, 48, 56, 64, 72, 80, 96, 128, 256 };

        /// <summary>Where the multi-size icon drawn with a temporary PNG preview is kept.</summary>
        public static string IcoFor(string pngPath) => Path.ChangeExtension(pngPath, ".grid.ico");

        /// <summary>Renders on an STA thread, since shell image calls can be slow and need one.</summary>
        public static Task RenderAsync(IReadOnlyList<Member> members, string pngPath, string icoPath) {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() => {
                try { Render(members, pngPath, icoPath); done.SetResult(true); }
                catch (Exception ex) { done.SetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return done.Task;
        }

        public static void Render(IReadOnlyList<Member> members, string pngPath, string icoPath) {
            var sources = members.Select(m => Source.Open(m)).ToList();
            try {
                var frames = new List<byte[]>();
                byte[] full = null;
                foreach (int size in Sizes) {
                    using var canvas = Compose(sources, size);
                    if (size == FullSize) { full = Png(canvas); frames.Add(full); }
                    else frames.Add(Dib(canvas));
                }
                WriteAtomic(icoPath, Ico(frames));
                WriteAtomic(pngPath, full);
            }
            finally { foreach (var s in sources) s?.Dispose(); }
        }

        /// <summary>Redraws every existing group's generated grid icon. Icons the user chose are left alone.</summary>
        public static int RegenerateAll(TextWriter log) {
            int count = 0;
            using var doc = JsonDocument.Parse(File.ReadAllText(JsonConfigHelper.GetDefaultConfigPath()));
            foreach (var group in doc.RootElement.EnumerateObject()) {
                try {
                    if (!group.Value.TryGetProperty("groupIcon", out var iconProp) || !group.Value.TryGetProperty("path", out var paths)) continue;
                    string ico = iconProp.GetString();
                    if (string.IsNullOrEmpty(ico)) continue;
                    int grid = ico.EndsWith("_grid.ico", StringComparison.OrdinalIgnoreCase) ? 2
                        : ico.EndsWith("_grid3.ico", StringComparison.OrdinalIgnoreCase) ? 3 : 0;
                    if (grid == 0 || !File.Exists(ico)) continue;
                    var members = new List<Member>();
                    foreach (var p in paths.EnumerateObject().Take(grid * grid)) {
                        string stored = p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("icon", out var i) ? i.GetString() : null;
                        members.Add(new Member(p.Name, stored));
                    }
                    if (members.Count == 0) continue;
                    Render(members, Path.ChangeExtension(ico, ".png"), ico);
                    log?.WriteLine("ok " + ico);
                    count++;
                }
                catch (Exception ex) { log?.WriteLine("failed " + group.Name + ": " + ex.Message); }
            }
            SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
            return count;
        }

        // Same slots as before: two apps on a diagonal, otherwise row by row. The grid spans the whole canvas.
        static Bitmap Compose(List<Source> sources, int size) {
            var canvas = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(canvas);
            using var wrap = new ImageAttributes();
            wrap.SetWrapMode(WrapMode.TileFlipXY); // no halo from beyond the icon's edge
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int n = sources.Count;
            int cells = n <= 2 ? (n == 2 ? 2 : 1) : (int)Math.Ceiling(Math.Sqrt(n));
            int gap = cells > 1 ? Math.Max(1, (int)Math.Round(size * GapFraction)) : 0;
            int cell = (size - gap * (cells - 1)) / cells;
            for (int i = 0; i < n; i++) {
                if (sources[i] == null) continue;
                int col = n == 2 ? i : i % cells;
                int row = n == 2 ? 1 - i : i / cells;
                int x = cells > 1 ? (size - cell) * col / (cells - 1) : 0;
                int y = cells > 1 ? (size - cell) * row / (cells - 1) : 0;
                Place(g, wrap, sources[i].At(cell), x, y, cell);
            }
            return canvas;
        }

        static void Place(Graphics g, ImageAttributes wrap, Bitmap icon, int x, int y, int cell) {
            double k = Math.Min((double)cell / icon.Width, (double)cell / icon.Height);
            int w = Math.Max(1, (int)Math.Round(icon.Width * k)), h = Math.Max(1, (int)Math.Round(icon.Height * k));
            g.InterpolationMode = w == icon.Width && h == icon.Height ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            g.DrawImage(icon, new Rectangle(x + (cell - w) / 2, y + (cell - h) / 2, w, h), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, wrap);
        }

        /// <summary>One app's artwork: its best full-size image, and its own icon at smaller sizes when the shell has one.</summary>
        sealed class Source : IDisposable {
            Bitmap full;
            string shellPath;
            double margin;
            readonly Dictionary<int, Bitmap> byCell = new Dictionary<int, Bitmap>();

            public static Source Open(Member m) {
                Bitmap stored = null, shell = null;
                string iconsDir = Path.Combine(AppPaths.BaseDataPath, "Icons") + Path.DirectorySeparatorChar;
                try { if (!string.IsNullOrEmpty(m.IconPath) && File.Exists(m.IconPath)) stored = FromFile(m.IconPath); } catch { }
                bool custom = stored != null && !m.IconPath.StartsWith(iconsDir, StringComparison.OrdinalIgnoreCase);
                if (!custom) try { shell = FromShell(m.FilePath, FullSize, true); } catch { }
                try {
                    // An app with no large icon comes back as a tiny glyph on a big tile, and a .url as a generic
                    // page: only trust the shell when it shows the same picture AppGroup stored.
                    if (shell != null && stored != null && !SamePicture(stored, shell)) { shell.Dispose(); shell = null; }
                    if (shell == null && stored == null) return null;
                    var source = new Source();
                    if (shell != null) {
                        source.full = Trim(shell);
                        source.shellPath = m.FilePath;
                        source.margin = 1 - (double)Math.Max(source.full.Width, source.full.Height) / Math.Max(shell.Width, shell.Height);
                    }
                    else source.full = Trim(stored);
                    return source;
                }
                finally { stored?.Dispose(); shell?.Dispose(); }
            }

            public Bitmap At(int cell) {
                if (shellPath == null || cell >= 128) return full;
                if (byCell.TryGetValue(cell, out var known)) return known;
                Bitmap best = null;
                try {
                    int ask = (int)Math.Ceiling(cell / Math.Max(0.5, 1 - margin));
                    // Ask once more if the trimmed result missed the cell, so it's drawn 1:1 rather than rescaled.
                    for (int attempt = 0; attempt < 2; attempt++) {
                        using var raw = FromShell(shellPath, ask, false);
                        if (raw == null) break;
                        var trimmed = Trim(raw);
                        best?.Dispose();
                        best = trimmed;
                        int got = Math.Max(best.Width, best.Height);
                        if (got == cell) break;
                        ask += cell - got;
                        if (ask < 1) break;
                    }
                }
                catch { }
                if (best != null && !SamePicture(full, best)) { best.Dispose(); best = null; }
                byCell[cell] = best ?? full;
                return byCell[cell];
            }

            public void Dispose() {
                foreach (var b in byCell.Values) if (!ReferenceEquals(b, full)) b.Dispose();
                full?.Dispose();
            }
        }

        // ------------------------------------------------------------ images

        static Bitmap FromFile(string path) {
            using var ms = new MemoryStream(File.ReadAllBytes(path));
            using Bitmap raw = Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase)
                ? new Icon(ms, FullSize, FullSize).ToBitmap() : new Bitmap(ms);
            var copy = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(copy);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
            return copy;
        }

        static Bitmap Trim(Bitmap src) {
            var d = src.LockBits(new Rectangle(0, 0, src.Width, src.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int x0 = src.Width, y0 = src.Height, x1 = -1, y1 = -1;
            try {
                var row = new byte[d.Width * 4];
                for (int y = 0; y < d.Height; y++) {
                    Marshal.Copy(IntPtr.Add(d.Scan0, y * d.Stride), row, 0, row.Length);
                    for (int x = 0; x < d.Width; x++) {
                        if (row[x * 4 + 3] <= 16) continue;
                        if (x < x0) x0 = x;
                        if (x > x1) x1 = x;
                        if (y < y0) y0 = y;
                        if (y > y1) y1 = y;
                    }
                }
            }
            finally { src.UnlockBits(d); }
            var area = x1 < 0 ? new Rectangle(0, 0, src.Width, src.Height) : new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
            return src.Clone(area, PixelFormat.Format32bppArgb);
        }

        const int ThumbSize = 24;

        // Compares the two, margins trimmed, at a small size on a neutral background.
        static bool SamePicture(Bitmap a, Bitmap b) {
            using var ta = Trim(a);
            using var tb = Trim(b);
            using var sa = Thumb(ta);
            using var sb = Thumb(tb);
            long total = 0;
            for (int y = 0; y < ThumbSize; y++)
                for (int x = 0; x < ThumbSize; x++) {
                    Color p = sa.GetPixel(x, y), q = sb.GetPixel(x, y);
                    total += Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B);
                }
            return total / (3.0 * ThumbSize * ThumbSize) < 24; // of 255
        }

        static Bitmap Thumb(Bitmap b) {
            var t = new Bitmap(ThumbSize, ThumbSize, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(t);
            g.Clear(Color.FromArgb(128, 128, 128));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(b, 0, 0, ThumbSize, ThumbSize);
            return t;
        }

        // ------------------------------------------------------------ the shell's icon

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap); }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public short bmPlanes, bmBitsPixel; public IntPtr bmBits; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, [In] ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
        [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] static extern int GetObject(IntPtr h, int size, ref BITMAP b);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("shell32.dll")] static extern void SHChangeNotify(int ev, uint flags, IntPtr a, IntPtr b);
        const int SHCNE_ASSOCCHANGED = 0x08000000, SIIGBF_BIGGERSIZEOK = 1, SIIGBF_ICONONLY = 4;

        static Bitmap FromShell(string path, int px, bool biggerOk) {
            Guid iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var f) != 0 || f == null) return null;
            try {
                int flags = SIIGBF_ICONONLY | (biggerOk ? SIIGBF_BIGGERSIZEOK : 0);
                if (f.GetImage(new SIZE { cx = px, cy = px }, flags, out IntPtr hbm) != 0 || hbm == IntPtr.Zero) return null;
                try { return FromHBitmap(hbm); }
                finally { DeleteObject(hbm); }
            }
            finally { Marshal.ReleaseComObject(f); }
        }

        // The DIB is premultiplied and may be stored bottom-up; straighten both.
        static Bitmap FromHBitmap(IntPtr hbm) {
            var bm = new BITMAP();
            if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.bmBits == IntPtr.Zero || bm.bmBitsPixel != 32) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            var result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var d = result.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try {
                var row = new byte[w * 4];
                for (int y = 0; y < h; y++) {
                    int from = bm.bmHeight > 0 ? h - 1 - y : y;
                    Marshal.Copy(IntPtr.Add(bm.bmBits, from * bm.bmWidthBytes), row, 0, row.Length);
                    for (int x = 0; x < w; x++) {
                        int a = row[x * 4 + 3];
                        if (a == 0 || a == 255) continue;
                        for (int c = 0; c < 3; c++) row[x * 4 + c] = (byte)Math.Min(255, row[x * 4 + c] * 255 / a);
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(d.Scan0, y * d.Stride), row.Length);
                }
            }
            finally { result.UnlockBits(d); }
            return result;
        }

        // ------------------------------------------------------------ files

        static void WriteAtomic(string path, byte[] data) {
            string temp = path + ".new";
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, true);
        }

        static byte[] Png(Bitmap b) {
            using var ms = new MemoryStream();
            b.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }

        // A classic icon entry: header, BGRA bottom-up, then an unused 1-bit mask.
        static byte[] Dib(Bitmap b) {
            int s = b.Width;
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(s * s * 4); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            var d = b.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try {
                var row = new byte[s * 4];
                for (int y = s - 1; y >= 0; y--) { Marshal.Copy(IntPtr.Add(d.Scan0, y * d.Stride), row, 0, row.Length); w.Write(row); }
            }
            finally { b.UnlockBits(d); }
            w.Write(new byte[((s + 31) / 32) * 4 * s]);
            w.Flush();
            return ms.ToArray();
        }

        static byte[] Ico(List<byte[]> frames) {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write((short)0); w.Write((short)1); w.Write((short)frames.Count);
            int offset = 6 + 16 * frames.Count;
            for (int i = 0; i < frames.Count; i++) {
                int s = Sizes[i];
                w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(frames[i].Length); w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (var f in frames) w.Write(f);
            w.Flush();
            return ms.ToArray();
        }
    }
}
