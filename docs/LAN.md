# LAN games
Several people and computers in the skirmish modes, on all their maps, up to the eight slots of the original. Only local networks: no internet play.

## How it works
- Lockstep, as in the original (one host relays): every PC runs the same `Battle`; only orders go over the network. `LanSession` (src/Net): the
  host collects them and sends a turn every 3 ticks; a client runs a tick when its turn has arrived. The host stops for a player who is more than
  120 ticks behind. Clients run at the host's pace, a little faster when turns have piled up. The game speed slider has no effect.
- `Command` + `Battle.Execute` are the only way from the screen into the simulation, in single games too (`MissionView.Issue`). A move in formation is one
  command and is worked out by every PC in the same tick.
- **`MissionView.MyTeam`** is the team this PC plays (0 in single games). Everything that shows something asks it; the simulation doesn't know it.
- Results: the scripts only know the player of team 0, so `Battle.Judge` decides for every human team by the same rules, `Battle.StatusOf(team)`. Their
  messages about the result are replaced by the own one. guess: in the star base modes the first decision between two players decides it for both.
- Every 60 ticks the clients send a checksum of the battle. If one differs, the game ends for everybody with a message.
- The start waits until everybody has loaded. Whoever doesn't answer is shown with a window; the host can drop them after 10 s, it happens by itself after
  40 s (loading: 90 s). The computer goes on with the ships of a player who has left (brain `fight`, as in the original).
- No difficulty, no pause (Esc and other windows don't stop the battle), no saving. Without the focus the game goes on.

## Limits
- Both PCs need the same build (the module id of the program is compared) and the same game files (hash over ships, scripts, maps and hit shapes; the language
  may differ).
- The simulation uses `float` and `MathF`. With the same .NET runtime on x64 the results are the same; processors without FMA could differ in `Sin`/`Cos`.
  The checksum would notice.
- shortcut: when the host leaves, the game ends; the original hands it to another player. Needs the state of all peers at every PC.
- Chat goes to everybody. The original can choose the receivers.
- Nobody can join a running battle, as in the original.

## Security
Nothing from the network is trusted (`Wire`): lengths, counts, indices and enums have ranges, a fleet must be what the shop sells and be paid for, a player only
commands the own ships, texts are cut and shown as plain text. Whoever sends anything else is dropped. No reflection, no files, no code. Only private,
link-local and loopback IPv4 addresses get an answer. Sockets are open only while hosting, searching or playing.

## Screens
Main menu -> name (group 0x11) -> `LanGamesPage` (0x0f) -> create (0x10) or join -> `SkirmishPage` (0x16, group 0x12) -> battle -> `ScorePage`.
The host sets mode, map, credits, goal and slots (Computer, Closed, Available, Drop); everybody chooses race, team and fleet and turns the light on.
In the instant modes the fleet is bought and the player ready at once.

## Testing
`LanTests` joins three battles over the real protocol, with delays, cut lines and garbage. Two games on one PC:

    --ui=MainMenu --lan=28411 --settings=FILE --click=...      # only 127.0.0.1, so the firewall doesn't ask
