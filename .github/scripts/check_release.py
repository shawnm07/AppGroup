# Replaces the <!--agx-release-->...<!--/agx-release--> sentence in README.md once iandiv/AppGroup
# publishes the Notification Badges extension (tag agx-NotificationBadges-* or a NotificationBadges.agx asset).
import json, os, re, subprocess, sys

with open("README.md", encoding="utf-8", newline="") as f:
    text = f.read()
if "<!--agx-release-->" not in text:
    print("README already updated; nothing to do.")
    sys.exit(0)

out = subprocess.run(["gh", "api", "repos/iandiv/AppGroup/releases?per_page=100"],
                     check=True, capture_output=True, text=True, encoding="utf-8").stdout
releases = json.loads(out)

def is_badges(r):
    if r.get("draft") or r.get("prerelease"):
        return False
    if r["tag_name"].lower().startswith("agx-notificationbadges"):
        return True
    return any(a["name"].lower() == "notificationbadges.agx" for a in r.get("assets", []))

hits = [r for r in releases if is_badges(r)]
if not hits:
    print("Notification Badges has not been released yet.")
    sys.exit(0)

first = min(hits, key=lambda r: r["published_at"])
name = " ".join((first.get("name") or first["tag_name"]).split())  # one line, safe for GITHUB_OUTPUT
sentence = f"It shipped on {first['published_at'][:10]} as [{name}]({first['html_url']})."
text = re.sub(r"<!--agx-release-->.*?<!--/agx-release-->", lambda m: sentence, text, flags=re.S)
with open("README.md", "w", encoding="utf-8", newline="") as f:
    f.write(text)
print("Updated README:", sentence)
with open(os.environ.get("GITHUB_OUTPUT", os.devnull), "a") as f:
    f.write(f"shipped={name}\nurl={first['html_url']}\n")
