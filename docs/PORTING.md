# Porting guide

Goal: a Godot 4.8 C# port of *Star Trek: DS9 - Dominion Wars* (2001). The player supplies their own installation;
the port reads it at runtime and never writes to it. No game data in this repository, ever: no pictures, sounds, films, scripts or texts.

## Rules
- Behaviour comes from the exe / data, not from guesses. When something is guessed, say so in a one-line comment `// guess: ...`.
- Addresses are those of `ds9dw.exe` 1.03g (German, image base 0x400000).
- `src/Formats`, `src/Sim`: plain C#, no Godot types. `src/Game`: Godot code. World axes and units in Sim = the original's.
- Original textures only, no upscaling.
- Small, direct code. No speculative options or abstractions. Comments say why, with exe addresses for facts taken from it.
- Each subsystem leaves tests in `tests/core/<Name>Tests.cs` (public static void X(GameData)); they run against the real data.
- Text files in the archives are cp1252 (`Encoding.Latin1` is fine except for 0x80-0x9f).
- To look at a screen: `./shot.sh "$(pwd -W)/shots/x.png" --screen=ClassName` (off-screen, `pwd -W` is Git Bash's).

## Installations
`GameData.Open` takes any folder of an installation, the exe, or a folder up to two levels above it. Checked at the start, each with its own message:
- Needed: `ds9blt.blt`, `ds9dat.blt`, `shipcapt.mis` (version 13) and one exe with the game's texts, whatever its name (`ds9dw.exe` is tried first).
- Optional: `ds9media.blt`, `rs/Video/*.bik`, custom missions. `GameData.Missing` lists the first two; music, voices and films are skipped then.
- In the exe the string table is the longest row of pointers to texts, the mission table is the pair of campaigns with 0x2xx / 0x4xx entries, labels are
  widget records with their id, the effect programs are the longest row of pointers to code of the effect interpreter. Packed or encrypted programs (SafeDisc, SecuROM, UPX) can't be read.
- Fixed by 1.03g and not checked against other versions: string and sound ids, model, picture and multiplayer map numbers. If another version numbers its
  texts differently, labels will be wrong; the number of texts is in the log (1603 in 1.03g).
- Tests: `InstallTests` makes a moved, rebased exe with other texts and broken installations. Real files of other versions were not available.

## Commands
    dotnet build DominionWars.csproj            # needed before shot.sh
    dotnet run --project tests/core -c Release -- "<installation>" [filter]
