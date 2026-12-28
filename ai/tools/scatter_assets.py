"""散图同步和体检共用的只读资源清单。"""
import json
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
ASSETS = ROOT / "UIProject/assets"
UI = ROOT / "new_260409/ui"
PREFIX = Path("image/fgui/scatter")
ENGINE = UI / PREFIX
MIRROR = UI / "AppBundle/user_files" / PREFIX
MANIFESTS = tuple(root / name for root in (ENGINE, MIRROR)
                  for name in ("manifest.bytes", "manifest.json"))


def key(entry):
    return entry["PackageId"], entry["ItemId"]


def read_manifests():
    """只允许用完整副本补缺，不用不一致的镜像覆盖运行时清单。"""
    manifest = original = reference = None
    missing = []
    for path in MANIFESTS:
        if not path.is_file():
            missing.append(path)
            continue
        payload = path.read_bytes()
        data = json.loads(payload)
        entries = {key(entry): entry for entry in data["Entries"]}
        if len(entries) != len(data["Entries"]):
            raise ValueError(f"清单内 PackageId / ItemId 重复：{path}")
        if manifest is None:
            manifest, original, reference = data, payload, entries
        elif entries != reference or data.get("Version") != manifest.get("Version"):
            raise ValueError(f"清单副本冲突，请核对后重新同步：{path}")
    return manifest or {"Version": 1, "Entries": []}, original, missing


@dataclass(frozen=True)
class Export:
    folder: str
    package_id: str
    item_id: str
    source: Path
    relative: Path
    mapped: bool

    @property
    def engine(self):
        return ENGINE / self.relative

    @property
    def mirror(self):
        return MIRROR / self.relative


def collect_images(manifest):
    mapping = {key(entry): entry for entry in manifest["Entries"]}
    names = {entry["PackageId"]: entry["PackageName"] for entry in manifest["Entries"]}
    exports, live, packages = [], set(), set()
    for xml in sorted(ASSETS.glob("*/package.xml")):
        package = ET.parse(xml).getroot()
        pid = package.attrib["id"]
        packages.add(pid)
        for image in package.iter("image"):
            iid = image.attrib["id"]
            # 组件内部图片也可能被引用，只有“新增导出项”才需要过滤 exported。
            live.add((pid, iid))
            if image.get("exported") != "true":
                continue
            name = image.attrib["name"]
            folder = names.get(pid, xml.parent.name)
            source = xml.parent / image.get("path", "").lstrip("/\\") / name
            entry = mapping.get((pid, iid))
            if entry is not None:
                path = Path(entry["ImagePath"].replace("\\", "/").lstrip("/"))
                relative = path.relative_to(PREFIX)
            else:
                relative = Path(folder) / f"{iid}__{Path(name).stem}.png"
            source.resolve().relative_to(xml.parent.resolve())
            if relative.anchor or ".." in relative.parts or relative.suffix.lower() != ".png":
                raise ValueError(f"无效的散图路径：{pid}/{iid} {relative}")
            exports.append(Export(folder, pid, iid, source, relative, entry is not None))
    if not packages:
        raise ValueError(f"未找到 FairyGUI 包：{ASSETS}")
    return exports, live, packages
