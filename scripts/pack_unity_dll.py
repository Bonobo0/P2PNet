#!/usr/bin/env python3
"""
P2PNet 바이너리(DLL) UPM 패키지를 만들고, 원하면 게임 프로젝트에 설치합니다.

게임 프로젝트에 P2PNet 소스를 두지 않으려고 씁니다. Unity가 직접 컴파일한 어셈블리를 쓰므로 게임 프로젝트에서
소스로 컴파일되는 LiteNetLib(asmdef 어셈블리)와 참조가 그대로 맞습니다.

1. unity/ 개발 프로젝트를 Release 코드 최적화로 batchmode 컴파일합니다(-releaseCodeOptimization).
2. Library/ScriptAssemblies의 P2PNet.Protocol/Core/Unity/Steam/Editor DLL과 PDB, 소스 생성기 DLL을 모아
   unity/Build/com.bonobo.p2pnet에 패키지를 만듭니다. PDB에는 소스가 들어가지 않고 경로와 줄 번호만 들어갑니다.
   메타 GUID는 고정이라 다시 설치해도 씬/프리팹 참조가 유지됩니다.
3. --install PROJECT: PROJECT/Packages/com.bonobo.p2pnet을 이 패키지로 바꿉니다(임베디드 패키지).
   - manifest의 file: 의존성(패키지 폴더 밖을 가리키는 것)은 지웁니다. 임베디드 패키지가 쓰입니다.
   - 씬/프리팹/에셋의 P2PNet 스크립트 참조(.cs GUID)를 DLL 안의 클래스 참조(fileID + DLL GUID)로 바꿉니다.
   - asmdef의 P2PNet asmdef 참조를 지웁니다(DLL은 자동 참조). overrideReferences인 asmdef에는 DLL을 precompiledReferences로 넣습니다.

사용법: scripts/pack-unity-dll.sh [--skip-compile] [--install PROJECT ...]
"""
import argparse
import json
import os
import re
import shutil
import struct
import subprocess
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
DEV_PROJECT = os.path.join(ROOT, "unity")
SOURCE_PACKAGE = os.path.join(DEV_PROJECT, "Packages", "com.bonobo.p2pnet")
OUT = os.path.join(DEV_PROJECT, "Build", "com.bonobo.p2pnet")
SCRIPT_ASSEMBLIES = os.path.join(DEV_PROJECT, "Library", "ScriptAssemblies")
UNITY_EDITOR = os.environ.get("UNITY_PATH")
PACKAGE_NAME = "com.bonobo.p2pnet"

# (어셈블리, 패키지 안 폴더, DLL GUID, PDB GUID, 에디터 전용)
ASSEMBLIES = [
    ("P2PNet.Protocol", "Runtime", "982523b18336403499a9e09eb2c5ee79", "00569c821e8343dbab0c38810b770be4", False),
    ("P2PNet.Core", "Runtime", "da92da302cad4cb288ba393baa46da5a", "7cc85122976b4f8abe9b29775474cee5", False),
    ("P2PNet.Unity", "Runtime", "069e3a676a154500bd84d6d2dd3a07b0", "07aeda3323dc47d1987df5e2fc840e49", False),
    ("P2PNet.Editor", "Editor", "a5fc45a0ef714c7b9d522dc69b7766fd", "f731837263f04efb910418e24577b6dd", True),
]
# Steam 모드 어댑터(Steamworks.NET 참조). 데스크톱 플레이어와 에디터에서만, STEAMWORKS_NET 심볼이 있을 때만 로드됩니다.
# 이 심볼은 Steamworks.NET 패키지가 설치되면 그 패키지의 에디터 스크립트가 Standalone 빌드 대상에 자동으로 넣습니다.
# Steamworks.NET이 없는 프로젝트에서는 DLL이 로드되지 않으므로 참조 오류가 나지 않습니다.
# 자동 참조를 끕니다(isExplicitlyReferenced). Steamworks.NET을 지웠는데 심볼만 남은 프로젝트에서 이 DLL이 로드에 실패해도
# 게임 어셈블리(Assembly-CSharp 등)까지 같이 로드되지 않는 일을 막기 위해서입니다. 어댑터는 스스로 등록하므로 참조할 필요가 없습니다.
STEAM_ASSEMBLY = ("P2PNet.Steam", "Runtime", "9a932d97cdd24d778989df07ae17b584", "6e1089e280ef4cc9826b54aabf56a0a6")
STEAM_DEFINE = "STEAMWORKS_NET"
SOURCE_GEN = ("P2PNet.SourceGen", "Analyzers", "21bc6ed3360f485d881b405ebb03ad5a")
FOLDER_GUIDS = {"Runtime": "267b7e26479444278699b118b36024e8", "Editor": "dae5b864b8bc49e5be7c38df802ad1e5",
                "Analyzers": "570c5b2eadcf45479e12e7cafdb4c4f4"}
PACKAGE_JSON_GUID = "5f03c66b15554c4392c9a564545832ea"
SOURCE_ASMDEFS = ["P2PNet.Protocol", "P2PNet.Core", "P2PNet.Unity", "P2PNet.Steam", "P2PNet.Editor"]


def fail(message):
    print(f"[pack] error: {message}", file=sys.stderr)
    sys.exit(1)


# ---- 1. 컴파일 ----

def compile_dev_project():
    if not UNITY_EDITOR:
        fail("UNITY_PATH is not set; set it to the Unity editor executable (e.g. /Applications/Unity/Hub/Editor/<version>/Unity.app/Contents/MacOS/Unity)")
    log = os.path.join(ROOT, "unity-logs", "pack-compile.log")
    os.makedirs(os.path.dirname(log), exist_ok=True)
    print(f"[pack] compiling {DEV_PROJECT} (release code optimization)")
    code = subprocess.run([UNITY_EDITOR, "-batchmode", "-nographics", "-quit", "-releaseCodeOptimization",
                           "-projectPath", DEV_PROJECT, "-logFile", log]).returncode
    with open(log, encoding="utf-8", errors="replace") as f:
        errors = [line.strip() for line in f if "error CS" in line]
    if code != 0 or errors:
        for line in errors[:20]:
            print("  " + line[:400])
        fail(f"Unity compile failed (exit {code}), log: {log}")


# ---- 2. 패키지 ----

def plugin_meta(guid, editor_only, analyzer=False):
    labels = "labels:\n- RoslynAnalyzer\n" if analyzer else ""
    any_enabled = 0 if (editor_only or analyzer) else 1
    editor_enabled = 0 if analyzer else 1
    exclude = "" if analyzer or editor_only else "        Exclude Editor: 0\n"
    return f"""fileFormatVersion: 2
guid: {guid}
{labels}PluginImporter:
  externalObjects: {{}}
  serializedVersion: 2
  iconMap: {{}}
  executionOrder: {{}}
  defineConstraints: []
  isPreloaded: 0
  isOverridable: 0
  isExplicitlyReferenced: 0
  validateReferences: 1
  platformData:
  - first:
      : Any
    second:
      enabled: {any_enabled}
      settings:
{exclude}        Exclude Linux64: 0
        Exclude OSXUniversal: 0
        Exclude Win: 0
        Exclude Win64: 0
  - first:
      Editor: Editor
    second:
      enabled: {editor_enabled}
      settings:
        DefaultValueInitialized: true
  userData:
  assetBundleName:
  assetBundleVariant:
"""


def steam_plugin_meta(guid):
    """에디터와 데스크톱 플레이어(Windows/macOS/Linux)에서만 켜고, STEAMWORKS_NET 심볼을 요구하는 관리 DLL 메타."""
    standalone = "".join(f"""  - first:
      Standalone: {target}
    second:
      enabled: 1
      settings:
        CPU: AnyCPU
""" for target in ("Linux64", "OSXUniversal", "Win", "Win64"))
    return f"""fileFormatVersion: 2
guid: {guid}
PluginImporter:
  externalObjects: {{}}
  serializedVersion: 2
  iconMap: {{}}
  executionOrder: {{}}
  defineConstraints:
  - {STEAM_DEFINE}
  isPreloaded: 0
  isOverridable: 0
  isExplicitlyReferenced: 1
  validateReferences: 1
  platformData:
  - first:
      : Any
    second:
      enabled: 0
      settings:
        Exclude Editor: 0
        Exclude Linux64: 0
        Exclude OSXUniversal: 0
        Exclude Win: 0
        Exclude Win64: 0
  - first:
      Editor: Editor
    second:
      enabled: 1
      settings:
        DefaultValueInitialized: true
{standalone}  userData:
  assetBundleName:
  assetBundleVariant:
"""


def default_meta(guid):
    return f"fileFormatVersion: 2\nguid: {guid}\nDefaultImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"


def folder_meta(guid):
    return f"fileFormatVersion: 2\nguid: {guid}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"


def text_meta(guid):
    return f"fileFormatVersion: 2\nguid: {guid}\nTextScriptImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"


def write(path, text):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


def build_package():
    if os.path.exists(OUT):
        shutil.rmtree(OUT)
    for folder, guid in FOLDER_GUIDS.items():
        os.makedirs(os.path.join(OUT, folder))
        write(os.path.join(OUT, folder + ".meta"), folder_meta(guid))

    for name, folder, dll_guid, pdb_guid, editor_only in ASSEMBLIES:
        for ext, guid in ((".dll", dll_guid), (".pdb", pdb_guid)):
            src = os.path.join(SCRIPT_ASSEMBLIES, name + ext)
            if not os.path.exists(src):
                fail(f"missing {src}; compile the dev project first")
            dst = os.path.join(OUT, folder, name + ext)
            shutil.copy2(src, dst)
            write(dst + ".meta", plugin_meta(guid, editor_only) if ext == ".dll" else default_meta(guid))

    name, folder, dll_guid, pdb_guid = STEAM_ASSEMBLY
    for ext, guid in ((".dll", dll_guid), (".pdb", pdb_guid)):
        src = os.path.join(SCRIPT_ASSEMBLIES, name + ext)
        if not os.path.exists(src):
            fail(f"missing {src}; the dev project must have com.rlabrecque.steamworks.net installed (unity/Packages/manifest.json)")
        dst = os.path.join(OUT, folder, name + ext)
        shutil.copy2(src, dst)
        write(dst + ".meta", steam_plugin_meta(guid) if ext == ".dll" else default_meta(guid))

    name, folder, guid = SOURCE_GEN
    src = os.path.join(SOURCE_PACKAGE, "Runtime", "Unity", "Plugins", "SourceGen", name + ".dll")
    dst = os.path.join(OUT, folder, name + ".dll")
    shutil.copy2(src, dst)
    write(dst + ".meta", plugin_meta(guid, False, analyzer=True))

    with open(os.path.join(SOURCE_PACKAGE, "package.json"), encoding="utf-8") as f:
        package = json.load(f)
    package.pop("samples", None)
    package["description"] = package.get("description", "") + " Binary build (DLL and PDB, no source)."
    write(os.path.join(OUT, "package.json"), json.dumps(package, indent=2, ensure_ascii=False) + "\n")
    write(os.path.join(OUT, "package.json.meta"), text_meta(PACKAGE_JSON_GUID))
    # 라이선스 본문과 저작권 표시는 재배포물에 함께 들어가야 합니다(Apache-2.0 4조).
    for name in ("LICENSE.md", "NOTICE.md"):
        for file in (name, name + ".meta"):
            src = os.path.join(SOURCE_PACKAGE, file)
            if not os.path.exists(src):
                fail(f"missing {src}")
            shutil.copy2(src, os.path.join(OUT, file))
    print(f"[pack] package: {OUT} (version {package.get('version')})")


# ---- 3. 설치 ----

def md4(data):
    """Unity 스크립트 fileID 계산용 MD4 (hashlib은 OpenSSL 설정에 따라 MD4가 없을 수 있음)."""
    def f(x, y, z): return (x & y) | (~x & z)
    def g(x, y, z): return (x & y) | (x & z) | (y & z)
    def h(x, y, z): return x ^ y ^ z
    def rotl(v, s): return ((v << s) | (v >> (32 - s))) & 0xFFFFFFFF
    msg = bytearray(data)
    bit_len = (8 * len(data)) & 0xFFFFFFFFFFFFFFFF
    msg.append(0x80)
    while len(msg) % 64 != 56:
        msg.append(0)
    msg += struct.pack("<Q", bit_len)
    a, b, c, d = 0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476
    for i in range(0, len(msg), 64):
        x = list(struct.unpack("<16I", msg[i:i + 64]))
        aa, bb, cc, dd = a, b, c, d
        for k, s in zip(range(16), [3, 7, 11, 19] * 4):
            a, b, c, d = d, rotl((a + f(b, c, d) + x[k]) & 0xFFFFFFFF, s), b, c
        for k, s in zip([0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15], [3, 5, 9, 13] * 4):
            a, b, c, d = d, rotl((a + g(b, c, d) + x[k] + 0x5A827999) & 0xFFFFFFFF, s), b, c
        for k, s in zip([0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15], [3, 9, 11, 15] * 4):
            a, b, c, d = d, rotl((a + h(b, c, d) + x[k] + 0x6ED9EBA1) & 0xFFFFFFFF, s), b, c
        a, b, c, d = (a + aa) & 0xFFFFFFFF, (b + bb) & 0xFFFFFFFF, (c + cc) & 0xFFFFFFFF, (d + dd) & 0xFFFFFFFF
    return struct.pack("<4I", a, b, c, d)


def script_file_id(namespace, class_name):
    """DLL 안 MonoScript의 로컬 fileID: MD4("s\\0\\0\\0" + namespace + name)의 앞 4바이트(int32 LE)."""
    digest = md4(("s\0\0\0" + (namespace or "") + class_name).encode("utf-8"))
    return struct.unpack("<i", digest[:4])[0]


def script_remap():
    """소스 패키지의 .cs GUID -> (fileID, DLL GUID). 파일 이름 = 클래스 이름인 스크립트만 해당합니다."""
    dll_guids = {name: guid for name, _, guid, _, _ in ASSEMBLIES}
    asm_roots = {
        "P2PNet.Protocol": os.path.join(SOURCE_PACKAGE, "Runtime", "Protocol"),
        "P2PNet.Core": os.path.join(SOURCE_PACKAGE, "Runtime", "Core"),
        "P2PNet.Unity": os.path.join(SOURCE_PACKAGE, "Runtime", "Unity"),
        "P2PNet.Editor": os.path.join(SOURCE_PACKAGE, "Editor"),
    }
    remap = {}
    for asm, root in asm_roots.items():
        for directory, _, files in os.walk(root):
            for file in files:
                if not file.endswith(".cs"):
                    continue
                path = os.path.join(directory, file)
                with open(path + ".meta", encoding="utf-8") as f:
                    guid = re.search(r"guid: ([0-9a-f]{32})", f.read()).group(1)
                with open(path, encoding="utf-8") as f:
                    source = f.read()
                ns = re.search(r"^\s*namespace\s+([\w.]+)", source, re.M)
                name = file[:-3]
                if not re.search(r"\b(class|struct)\s+" + re.escape(name) + r"\b", source):
                    continue
                remap[guid] = (script_file_id(ns.group(1) if ns else "", name), dll_guids[asm])
    return remap


def rewrite_script_references(project, remap):
    pattern = re.compile(r"\{fileID: 11500000, guid: ([0-9a-f]{32}), type: 3\}")
    changed = 0
    for directory, dirs, files in os.walk(os.path.join(project, "Assets")):
        for file in files:
            if not file.endswith((".unity", ".prefab", ".asset", ".mat", ".controller", ".playable")):
                continue
            path = os.path.join(directory, file)
            with open(path, encoding="utf-8", errors="surrogateescape") as f:
                text = f.read()
            new = pattern.sub(lambda m: "{fileID: %d, guid: %s, type: 3}" % remap[m.group(1)]
                              if m.group(1) in remap else m.group(0), text)
            if new != text:
                with open(path, "w", encoding="utf-8", errors="surrogateescape", newline="") as f:
                    f.write(new)
                changed += 1
    print(f"[pack] rewrote P2PNet script references in {changed} asset files")


def update_asmdefs(project):
    source_guids = set()
    for name in SOURCE_ASMDEFS:
        for directory, _, files in os.walk(SOURCE_PACKAGE):
            if name + ".asmdef.meta" in files:
                with open(os.path.join(directory, name + ".asmdef.meta"), encoding="utf-8") as f:
                    source_guids.add("GUID:" + re.search(r"guid: ([0-9a-f]{32})", f.read()).group(1))
    runtime_dlls = [name + ".dll" for name, _, _, _, editor_only in ASSEMBLIES if not editor_only]
    changed = 0
    for directory, _, files in os.walk(os.path.join(project, "Assets")):
        for file in files:
            if not file.endswith(".asmdef"):
                continue
            path = os.path.join(directory, file)
            with open(path, encoding="utf-8") as f:
                data = json.load(f)
            refs = data.get("references", [])
            kept = [r for r in refs if r not in SOURCE_ASMDEFS and r not in source_guids]
            if len(kept) == len(refs):
                continue
            data["references"] = kept
            if data.get("overrideReferences"):
                pre = data.setdefault("precompiledReferences", [])
                for dll in runtime_dlls:
                    if dll not in pre:
                        pre.append(dll)
            write(path, json.dumps(data, indent=4) + "\n")
            changed += 1
    print(f"[pack] updated {changed} asmdef files")


def update_manifest(project):
    path = os.path.join(project, "Packages", "manifest.json")
    with open(path, encoding="utf-8") as f:
        text = f.read()
    data = json.loads(text)
    dep = data.get("dependencies", {}).get(PACKAGE_NAME)
    # file:com.bonobo.p2pnet(Packages 안 폴더)은 그대로 둡니다. 밖을 가리키는 file: 경로는 임베디드 패키지로 대체합니다.
    if dep and dep.startswith("file:") and os.path.normpath(os.path.join(project, "Packages", dep[5:])) != os.path.join(project, "Packages", PACKAGE_NAME):
        new = re.sub(r'\n\s*"' + re.escape(PACKAGE_NAME) + r'":\s*"[^"]*",?', "", text, count=1)
        write(path, new)
        print(f"[pack] removed {PACKAGE_NAME}: {dep} from manifest (embedded package is used)")


def install(project):
    project = os.path.abspath(project)
    if not os.path.isdir(os.path.join(project, "Assets")):
        fail(f"not a Unity project: {project}")
    target = os.path.join(project, "Packages", PACKAGE_NAME)
    if os.path.exists(target):
        shutil.rmtree(target)
    shutil.copytree(OUT, target)
    update_manifest(project)
    rewrite_script_references(project, script_remap())
    update_asmdefs(project)
    print(f"[pack] installed into {target}")


def main():
    parser = argparse.ArgumentParser(description="Build the P2PNet binary (DLL) package and install it into projects")
    parser.add_argument("--skip-compile", action="store_true", help="use the current Library/ScriptAssemblies")
    parser.add_argument("--install", nargs="*", default=[], metavar="PROJECT")
    args = parser.parse_args()
    if not args.skip_compile:
        compile_dev_project()
    build_package()
    for project in args.install:
        install(project)


if __name__ == "__main__":
    main()
