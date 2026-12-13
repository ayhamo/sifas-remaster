# Timeline2018 (Unity 6 port)

The MV asset bundles were built with Unity 2018.4. There Timeline was the built-in `UnityEngine.Timeline.dll`, so each
bundle's MonoScripts for the timeline asset, its tracks and clips name the assembly `UnityEngine.Timeline`. In Unity 6
Timeline is the package `com.unity.timeline` with the assembly `Unity.Timeline`, and those references load as null
(`[MV] no TimelineAsset found`).

`Shim/` is an assembly named `UnityEngine.Timeline` with one empty subclass per Timeline class the bundles use, under the
same namespace and class name, so the bundles resolve to it and load unchanged. Each subclass derives from the real package
class through `Base/` (C# cannot name a base class with the same full name as the class being declared). Everything else
treats the loaded objects as the package classes. `ActivationPlayableAsset` is internal in the package and is rebuilt in
full (it only returns `Playable.Create`).

Classes found in the bundles: see `notes/unity6/MIGRATION.md`.
