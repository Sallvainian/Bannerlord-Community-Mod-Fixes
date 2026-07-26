# Licensing and credits

This is a mixed-ownership source repository. There is no repository-wide
license grant. Apply the license and notices in the relevant project directory.

## Project matrix

| Project | Original compatibility/port code | Upstream material and exclusions |
| --- | --- | --- |
| Banner Kings Redux - Diplomacy Compatibility | MIT, copyright 2026 Sallvainian | No Banner Kings, Diplomacy, Harmony, or TaleWorlds binaries/source are included. Their names and method contracts are referenced only for interoperability. |
| Better Troop HUD 1.4.7 port | Haarrdy's MIT license is preserved for the upstream code and permitted modifications. | The upstream README states that the icons are derived from TaleWorlds work and are not covered by the MIT license. Those source images are explicitly identified in the project's notices. The generated `.tpac` and `.rdc` UI resources built from them are tracked under `Module/` because they are part of the published release. |
| Relentless Smith - Banner Kings Redux Compatibility | MIT, copyright 2026 Sallvainian | Independently written interoperability code. No Relentless Smith or Banner Kings Redux DLL/source is included. Relentless Smith Concise is credited to Steam Workshop creator dirty kebab. |
| Captivity Events (Updated 1.4.7) | MIT, copyright 2026 Sallvainian, covering the safety layer under `Source/` only | The published release is one consolidated `zCaptivityEvents` module, so `Module/` carries the upstream Captivity Events binary, its events, images, sounds, and video, plus the Harmony and Mod Configuration Menu binaries it loads with. None of that is relicensed; it is redistributed exactly as released. No upstream *source* is included. The original Nexus page credits BadListener as creator and TheBadListener as uploader. |

## Better Troop HUD provenance

The port is based on Haarrdy's
[MB-BetterTroopHUD](https://github.com/Haarrdy/MB-BetterTroopHUD) repository at
commit `56015be090317f92783da19a8ced5e6441715813`. The original MIT license and
upstream README are retained in the project directory. See its
`THIRD_PARTY_NOTICES.md` for the non-MIT source-image paths.

## Tracked release payloads

Each project's `Module/` directory is the exact content of its published release
archive, tracked so the release workflow can package it without a self-hosted
machine. Where that archive bundles upstream material, the repository now
carries the same bytes that the GitHub Release and the Nexus Mods file already
distribute. This changes where the material is stored, not what is distributed
or under whose terms.

A license header in a project directory applies to that project's original
code. It does not extend to upstream binaries or assets sitting beside it in
`Module/`, which remain under their authors' terms.

## External projects

The repository references Bannerlord, TaleWorlds assemblies, Harmony, Banner
Kings Redux, Diplomacy Fork, Relentless Smith Concise, Captivity Events,
Default Captivity Events, ButterLib, UIExtenderEx, and Mod Configuration Menu
as external dependencies. Their licenses and distribution terms remain their
authors' terms. A dependency reference is not a license to redistribute it.

Mount & Blade, Bannerlord, and related names and assets belong to TaleWorlds
Entertainment. Other project names belong to their respective owners. This
repository is not an official TaleWorlds or upstream-mod release.
