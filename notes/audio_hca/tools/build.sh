#!/bin/bash
# Compiles HcaTest.cs with the game's decoder sources using Unity's bundled .NET 6 (csc.dll) into ../bin/HcaTest.dll.
# Run: "$DOTNET" ../bin/HcaTest.dll <mode> ...   (DOTNET printed below)
set -e; cd "$(dirname "$0")"
E="D:/Program Files/Unity/6000.3.28f1/Editor/Data"; DN="$E/NetCoreRuntime/dotnet.exe"; R="$E/NetCoreRuntime/shared/Microsoft.NETCore.App/6.0.21"
S=../../../unity/SifasRemaster/Assets/Scripts/Download
mkdir -p ../bin
refs=(); for f in System.Runtime System.Console System.Private.CoreLib System.Runtime.Extensions netstandard System.Collections System.Linq System.Text.Encoding.Extensions System.Globalization; do [ -f "$R/$f.dll" ] && refs+=("-r:$R/$f.dll"); done
"$DN" "$E/DotNetSdkRoslyn/csc.dll" -nologo -optimize+ -unsafe -nostdlib -out:../bin/HcaTest.dll "${refs[@]}" HcaTest.cs $S/Hca.cs $S/HcaTables.cs $S/AudioPaths.cs $S/Json.cs
cat > ../bin/HcaTest.runtimeconfig.json <<J
{ "runtimeOptions": { "tfm": "net6.0", "framework": { "name": "Microsoft.NETCore.App", "version": "6.0.21" } } }
J
echo "DOTNET=$DN"
