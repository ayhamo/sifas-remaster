#!/bin/sh
# Compiles unity/SifasMvPlayer/Assets/Scripts/Download (the downloader source) + the test harness with the Unity 2018.4 editor's Mono (mcs, .NET 4.x profile) in the
# sifas-unity container. Usage (Git Bash): MSYS_NO_PATHCONV=1 sh downloader/test/build.sh
exec docker exec sifas-unity bash -c 'cd /work/downloader && mkdir -p test_out/bin && \
  M=/opt/unity/Editor/Data/MonoBleedingEdge; \
  $M/bin/mono $M/lib/mono/4.5/mcs.exe -nologo -langversion:7 -optimize+ -sdk:4.7.1 -t:library -out:test_out/bin/SifasDownload.dll ../unity/SifasMvPlayer/Assets/Scripts/Download/*.cs && \
  $M/bin/mono $M/lib/mono/4.5/mcs.exe -nologo -langversion:7 -optimize+ -sdk:4.7.1 -r:test_out/bin/SifasDownload.dll -out:test_out/bin/dltest.exe test/Program.cs && echo BUILD OK'
