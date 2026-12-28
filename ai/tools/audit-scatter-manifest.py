"""检查显式导出图片、实际映射路径和两处运行时清单。"""
import sys
import xml.etree.ElementTree as ET

from scatter_assets import ROOT, collect_images, read_manifests


try:
    manifest, _, missing = read_manifests()
    exports, _, _ = collect_images(manifest)
except (OSError, ValueError, KeyError, ET.ParseError) as exc:
    sys.exit(f"散图体检失败：{exc}")

no_map = no_mirror = no_engine = 0
gaps = []
for item in exports:
    mirror, engine = item.mirror.is_file(), item.engine.is_file()
    no_map += not item.mapped
    no_mirror += not mirror
    no_engine += not engine
    if not (item.mapped and mirror and engine):
        status = ["ok" if present else "MISS" for present in (item.mapped, mirror, engine)]
        gaps.append(f"{item.folder}\t{item.package_id}\t{item.item_id}\t{item.relative}\t" + "\t".join(status))

print('exported images in UIProject :', len(exports))
print('no manifest mapping          :', no_map)
print('no scatter png in user_files :', no_mirror)
print('no scatter png in ui/image   :', no_engine, '  <-- 引擎实际读取的根')
print('broken (either)              :', len(gaps))
print('OK (mapped + both png)       :', len(exports) - len(gaps))

lines = [f"== 断链清单 ({len(gaps)}) ==", "folder\tpkgId\titemId\tpath\tmap\tu_files\tengine", *gaps]
for path in missing:
    print("missing manifest copy        :", path)
    lines.append(f"[缺清单] {path}")
with (ROOT / '_scatter_gap.txt').open('w', encoding='utf-8') as report:
    report.write('\n'.join(lines) + '\n')
raise SystemExit(1 if gaps or missing else 0)
