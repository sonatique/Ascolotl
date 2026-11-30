"""Generate PNG icons at all sizes + multi-size .ico from the cleaned SVG."""
import os, sys
from pathlib import Path

# Read the icon-photo.html to extract the SVG symbol
html_path = Path(__file__).parent / "icon-photo.html"
html_content = html_path.read_text(encoding="utf-8")

# We need a self-contained HTML page that renders just the icon at a given size
# Extract everything between the <svg ...defs...> block and reuse it
def make_render_page(size, dark=False):
    """Create an HTML page that renders the icon at exactly `size` px, with the dark-theme water if `dark`."""
    water = ' style="--water: url(#water-bg-dark)"' if dark else ""
    return f"""<!DOCTYPE html>
<html><head><meta charset="UTF-8">
<style>
  *, *::before, *::after {{ box-sizing: border-box; margin: 0; padding: 0; }}
  body {{ background: transparent; margin: 0; padding: 0; width: {size}px; height: {size}px; overflow: hidden; }}
  h1, .subtitle {{ display: none; }} /* the design page's heading, captured with the icon at 1024 px otherwise */
</style>
</head><body>
{html_content.split('<body>')[1].split('<div class="grid">')[0]}
<svg id="icon" width="{size}" height="{size}"{water}><use href="#axolotl-photo"/></svg>
</body></html>"""

sizes = [16, 24, 32, 48, 64, 128, 256, 512, 1024]
ico_sizes = [16, 24, 32, 48, 64, 128, 256]
# Dark-theme sizes: the MSIX taskbar's on a dark Windows theme, and the app's own in its dark theme
dark_sizes = [16, 24, 32, 48, 256]
out_dir = Path(__file__).parent / "icons"
out_dir.mkdir(exist_ok=True)
msix_dir = Path(__file__).parent / "../../packaging/msix/Assets"
# MSIX logos at 100% and 200% scale; the Square44x44 target sizes are copied below
msix_logos = {"Square150x150Logo": 150, "Square44x44Logo": 44, "StoreLogo": 50}

from playwright.sync_api import sync_playwright
from PIL import Image

with sync_playwright() as p:
    browser = p.chromium.launch()
    # One page for every render: each new page took seconds to open.
    page = browser.new_page()

    def render(size, out_path, dark=False):
        page.set_viewport_size({"width": size, "height": size})
        page.set_content(make_render_page(size, dark))
        page.locator("#icon").screenshot(path=str(out_path), omit_background=True)
        print(f"  {out_path.name}  ({os.path.getsize(out_path):,} bytes)")

    for size in sizes:
        render(size, out_dir / f"icon-{size}.png")
    for size in dark_sizes:
        render(size, out_dir / f"icon-dark-{size}.png", dark=True)
    for name, size in msix_logos.items():
        render(size, msix_dir / f"{name}.png")
        render(size * 2, msix_dir / f"{name}.scale-200.png")

    browser.close()

# Build .ico
print("\nBuilding app.ico...")
ico_images = []
for s in ico_sizes:
    img = Image.open(str(out_dir / f"icon-{s}.png"))
    ico_images.append(img)

ico_path = str(out_dir / "app.ico")
# Save from the largest image: Pillow drops every size bigger than the image it saves from
ico_images[-1].save(ico_path, format="ICO", sizes=[(s, s) for s in ico_sizes], append_images=ico_images[:-1])
print(f"  app.ico  ({os.path.getsize(ico_path):,} bytes)")

# Copy to app resources
import shutil
app_ico = Path(__file__).parent / "../../src/Ascolotl.App/Resources/app.ico"
app_png = Path(__file__).parent / "../../src/Ascolotl.App/Assets/app-icon.png"
shutil.copy2(ico_path, str(app_ico))
shutil.copy2(str(out_dir / "icon-256.png"), str(app_png))
shutil.copy2(str(out_dir / "icon-dark-256.png"), str(app_png.with_name("app-icon-dark.png")))
# Windows draws the taskbar and Start icon from altform-lightunplated on a light theme, from altform-unplated otherwise
for s in dark_sizes:
    for suffix, icon in [("", f"icon-{s}"), ("_altform-lightunplated", f"icon-{s}"), ("_altform-unplated", f"icon-dark-{s}")]:
        shutil.copy2(str(out_dir / f"{icon}.png"), str(msix_dir / f"Square44x44Logo.targetsize-{s}{suffix}.png"))
print(f"\nDeployed to:")
print(f"  {app_ico}")
print(f"  {app_png}")
print(f"  {msix_dir}")
print("\nDone!")
