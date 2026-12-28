#!/usr/bin/env python3
"""把 UIProject 里 exported="true" 的图片同步到运行时 scatter 机制。

背景（2026-10-03，2026-10-05 修订）：
    本项目不走 FGUI 官方图集打包，运行时由 src/FGUI/Render/SCERenderContext.cs 的
    scatter 机制解析位图：manifest[(pkgId, itemId)] -> ImagePath
    -> <散图根>/image/fgui/scatter/<包名>/<itemId>__<文件名>.png

    **散图根有两处，散图必须同时存在**（2026-10-05 实机归因）：
      1. ui/image/fgui/scatter/<包名>/            ← 引擎图像管线实际读取的根
      2. ui/AppBundle/user_files/image/fgui/scatter/<包名>/  ← WASM preopen 镜像

    只补第 2 处时图标**依旧不渲染**（实测：popup_01_buttonicon 在 user_files 侧存在、
    引擎侧缺失，关闭按钮空白；补到引擎侧后立即正常）。manifest 只决定 ImagePath，
    给不出文件本身，故缺失文件无法靠 manifest 兜底。

    在 FGUI 编辑器里新增/改名/跨包移动图片后，只发布包（fui.bytes）是不够的，
    必须补齐三处，否则运行时表现为「不渲染」：
      1. 散图文件拷到两处散图根（见上）
      2. manifest.json 追加 (pkgId, itemId) -> ImagePath 条目
      3. manifest.bytes 与 manifest.json 同内容（csproj 内嵌 bytes，运行时不读 json）
         —— 内嵌源是 ui/image/fgui/scatter/manifest.bytes

用法：
    python ai/tools/sync-fgui-scatter.py           # 增量补齐缺失项（不改已有条目）
    python ai/tools/sync-fgui-scatter.py --prune   # 清理已知包中确实删除的图片映射
    python ai/tools/sync-fgui-scatter.py --check   # 只体检不写入，缺项时返回非零

配套体检：python ai/tools/audit-scatter-manifest.py
"""
import argparse
import datetime
import json
import os
import re
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

from scatter_assets import ENGINE, MANIFESTS, PREFIX, ROOT, collect_images, key, read_manifests


# FGUI 图集（*_atlas<数字>[_<数字>].png，多页图集如 MainUI_atlas0_1.png）。本项目约定：
# 导出后删除图集、只保留散图，让 FGUI 走单图加载而非图集加载。
# 注意：模式锚定「_atlas<数字>」且必须以该形式结尾，避免误删
# 形如 jb800__BMFontTest_atlas.png 的普通散图（无数字后缀）。
ATLAS_RE = re.compile(r"_atlas\d+(_\d+)*\.png$", re.IGNORECASE)
FGUI_RUNTIME = os.path.join(ROOT, "new_260409", "ui", "AppBundle",
                            "user_files", "fgui")
# 散图根（图集也可能落在这里：user_files/image/fgui/scatter/<包>/）
SCATTER_RUNTIME = os.path.join(ROOT, "new_260409", "ui", "AppBundle",
                               "user_files", "image", "fgui")

def remove_atlases():
    """删除 FGUI 图集文件（运行时目录 + 镜像目录）。返回被删文件列表。"""
    removed = []
    roots = [FGUI_RUNTIME, SCATTER_RUNTIME, ENGINE]
    for root in roots:
        if not os.path.isdir(root):
            continue
        for dirpath, _dirnames, filenames in os.walk(root):
            for fn in filenames:
                if ATLAS_RE.search(fn):
                    p = os.path.join(dirpath, fn)
                    try:
                        os.remove(p)
                        removed.append(os.path.relpath(p, ROOT))
                    except OSError as exc:
                        print("   [图集删除失败] %s: %s" % (p, exc))
    return removed


def write_manifest(path, payload):
    # 同目录替换，避免运行中的客户端读到截断的 JSON。
    path.parent.mkdir(parents=True, exist_ok=True)
    temp = None
    try:
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as handle:
            temp = Path(handle.name)
            handle.write(payload)
        temp.replace(path)
    finally:
        if temp is not None:
            temp.unlink(missing_ok=True)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--prune", action="store_true", help="清理在现有包中已被删除的图片映射，不删除散图")
    ap.add_argument("--check", action="store_true", help="只体检不写入，发现缺项返回非零")
    args = ap.parse_args()

    manifest, original, missing_manifests = read_manifests()
    items, live, packages = collect_images(manifest)
    added = [item for item in items if not item.mapped]
    missing_src = [item for item in items if not item.source.is_file()]
    incomplete = [item for item in items if not (item.engine.is_file() and item.mirror.is_file())]
    # 未扫描到的包可能来自另一个工程；只清理本工程已知包中确实删除的 ID。
    stale = {key(e) for e in manifest["Entries"]
             if args.prune and e["PackageId"] in packages and key(e) not in live}

    print("exported images           :", len(items))
    print("missing manifest mapping  :", len(added))
    print("missing scatter png       :", len(incomplete))
    print("source png not found      :", len(missing_src))
    print("missing manifest copies   :", len(missing_manifests))
    if args.prune:
        print("stale manifest entries    :", len(stale))
    for item in missing_src:
        print("   [源图缺失]", item.source)
    if args.check:
        for item in added:
            print("   [缺映射]", item.relative)
        for item in incomplete:
            print("   [缺散图]", item.relative)
        for path in missing_manifests:
            print("   [缺清单]", path)
        return int(bool(missing_src or added or incomplete or missing_manifests or stale))

    if missing_src:
        print("源图缺失，未写入清单或清理图集。", file=sys.stderr)
        return 1

    for item in incomplete:
        # 发布后的图片可能经裁切或重新编码。仅缺一侧时应从已有副本补齐。
        source = next((p for p in (item.engine, item.mirror) if p.is_file()), item.source)
        for target in (item.engine, item.mirror):
            if not target.is_file():
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, target)

    if added or stale or original is None:
        entries = [e for e in manifest["Entries"] if key(e) not in stale]
        entries.extend({
            "PackageId": item.package_id,
            "PackageName": item.folder,
            "ItemId": item.item_id,
            "ItemName": item.source.name,
            "ImagePath": (PREFIX / item.relative).as_posix(),
        } for item in added)
        manifest["Entries"] = sorted(entries, key=lambda e: (e["PackageName"], e["ItemId"]))
        manifest["GeneratedAt"] = datetime.datetime.now().astimezone().isoformat()
        payload = json.dumps(manifest, ensure_ascii=False, indent=1).encode("utf-8")
        for path in MANIFESTS:
            write_manifest(path, payload)
    else:
        for path in missing_manifests:
            write_manifest(path, original)

    # 仅在资源与清单都已就位后清理图集。
    removed_atlases = remove_atlases()
    print("copied png                :", len(incomplete))
    print("added manifest entries    :", len(added))
    print("pruned manifest entries   :", len(stale))
    print("manifest total            :", len(manifest["Entries"]))
    print("removed atlas png         :", len(removed_atlases))
    for path in removed_atlases:
        print("   [删图集]", path)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, ET.ParseError) as exc:
        sys.exit(f"散图同步失败：{exc}")
