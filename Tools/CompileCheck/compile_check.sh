#!/bin/sh
# Compile-checks the project's C# outside Unity (Unity CLI is unlicensed here): Roslyn from the Unity install,
# references = Unity engine/editor DLLs + package assemblies Unity already built in Library/ScriptAssemblies.
# Usage: Tools/CompileCheck/compile_check.sh   -> prints errors, exit code != 0 on failure
U="E:/Unity/Editors/6000.3.30f1/Editor/Data"
P="E:/SailingGame/SailingGame"
OUT="${TMPDIR:-/tmp}/sg_compile"; mkdir -p "$OUT"
RSP="$OUT/refs.rsp"; : > "$RSP"
for f in "$U"/Managed/UnityEngine/*.dll "$U"/NetStandard/ref/2.1.0/netstandard.dll; do echo "-r:\"$f\"" >> "$RSP"; done
for f in "$U"/NetStandard/compat/2.1.0/shims/netfx/*.dll; do [ -f "$f" ] && echo "-r:\"$f\"" >> "$RSP"; done
for f in "$P"/Library/ScriptAssemblies/*.dll; do
  case "$(basename "$f")" in Assembly-CSharp*) ;; *) echo "-r:\"$f\"" >> "$RSP";; esac
done
find "$P/Assets" -name "*.dll" -path "*Plugins*" | while read f; do echo "-r:\"$f\"" >> "$RSP"; done
rm -f "$OUT/Assembly-CSharp.dll" "$OUT/Assembly-CSharp-Editor.dll"   # a failed build must not pass on the last good one
RT="$OUT/rt.rsp"; ED="$OUT/ed.rsp"; : > "$RT"; : > "$ED"
find "$P/Assets" -name "*.cs" | while read f; do
  case "$f" in */Editor/*) echo "\"$f\"" >> "$ED";; *) echo "\"$f\"" >> "$RT";; esac
done
COMMON="-nologo -noconfig -nostdlib -langversion:9 -nowarn:CS0618,CS0649,CS0414,CS0169,CS0067,CS1701 -define:UNITY_EDITOR;UNITY_6000_0_OR_NEWER;UNITY_2022_3_OR_NEWER;UNITY_2021_3_OR_NEWER;UNITY_STANDALONE_WIN;UNITY_STANDALONE;ENABLE_INPUT_SYSTEM -unsafe"
dotnet "$U/DotNetSdkRoslyn/csc.dll" $COMMON -target:library -out:"$OUT/Assembly-CSharp.dll" @"$RSP" @"$RT" 2>&1 | grep -E "error|rror CS" | head -40
[ -f "$OUT/Assembly-CSharp.dll" ] || { echo "runtime: FAILED"; exit 1; }
echo "runtime: OK"
dotnet "$U/DotNetSdkRoslyn/csc.dll" $COMMON -target:library -out:"$OUT/Assembly-CSharp-Editor.dll" @"$RSP" -r:"$OUT/Assembly-CSharp.dll" @"$ED" 2>&1 | grep -E "rror CS" | head -40
[ -f "$OUT/Assembly-CSharp-Editor.dll" ] && echo "editor: OK" || { echo "editor: FAILED"; exit 1; }
