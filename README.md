# Derail Valley Performance

Reduces stutters in Derail Valley by skipping repeated work and spreading expensive updates across frames. Each optimization has its own switch in Unity Mod Manager.

[Download the mod](https://github.com/Specter242/DVPerformance/releases/latest) · [Nexus Mods](https://www.nexusmods.com/derailvalley/mods/1944) · [Player guide](docs/player-readme.md)

## Installation

Download the **DVPerformance** ZIP from Releases and install it with Unity Mod Manager 0.32.4 or later. For a manual install, extract the `0DVPerformance` folder into the game's `Mods` directory. Keep the leading zero so the mod loads early. Restart the game after changing settings.

Version 0.1.1 was tested on Derail Valley Build 99. The optional bundle cache uses extra disk space to speed up later starts. See the [player guide](docs/player-readme.md) for cache management and troubleshooting.

## Source

[Main.cs](src/Performance/Main.cs) lists the individual optimizations. For ZCouplers, see the [coupler stress checks](src/Performance/AllocFixes/Main.cs) and [gadget anchor updates](src/Performance/CouplerAnchors.cs).

## Building

Use the .NET SDK and a copy of Derail Valley with Unity Mod Manager installed. The project targets .NET Framework 4.8 and references the game assemblies in place.

```sh
dotnet build src/Performance/DVPerformance.csproj -c Release -p:DvInstallDir="/path/to/Derail Valley"
```

To check the game methods and create an installable ZIP in `dist/`, start with a clean checkout and run the following command with Bash, Mono, Python 3 and zip installed.

```sh
DV_INSTALL_DIR="/path/to/Derail Valley" bash scripts/package.sh
```

## License

[MIT](LICENSE)
