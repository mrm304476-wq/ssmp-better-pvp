Better PvP
An add-on for SSMP (the Hollow Knight: Silksong multiplayer mod) that makes PvP fast and readable.

Status: early. Parts have been played with friends; the newest features (tool syncing, Clawline
damage, Witch heal balance) have had little or no testing. Please report what breaks.

What it does
  Player hits: no freeze frame or screen shake, a white puff, flash and hit sound, short knockback,
  stun and invulnerability. Hits from enemies and hazards stay vanilla.
  Parries: your needle clashes with other players' attacks and tools.
  Movement: players count as enemies for harpoon, pogo, sprint attacks and Witch heal.
  Tools SSMP does not send are copied to other players and deal 1 mask. Cogflies never attack players.
  The Clawline does 1 mask. The Witch crest heal attack does 2.
  Arena: the host beats all four of Sprintmaster Swift's races, then talks to Swift to turn that room
  into an arena with rounds, a scoreboard or free fight.

Install
  Needs BepInEx and SSMP 0.3.2. Put BetterPvP.dll in BepInEx/plugins/BetterPvP.
  Used it when it was called Snappy PvP? Delete the BepInEx/plugins/SnappyPvP folder.
  Everyone in a lobby needs the same version of BetterPvP.
  Host a game, then type /set pvp true in chat (Y).

Settings
  BepInEx/config/betterpvp.cfg (created after the first launch). The host's hit settings and arena
  settings apply to everyone. Test Dummy under [Testing] adds a sparring dummy in Bone Bottom.

Build
  Needs the .NET 10 SDK, the game, and SSMP installed in the game's plugins folder.
  cd BetterPvP && dotnet build -c Release
  If the game is not in the default Linux Steam folder, add -p:GameDir="path to the game".
  The build also copies the dll into the game. Tests: dotnet run --project BetterPvP.Tests

Credits
  SSMP is by Extremelyd1: https://github.com/Extremelyd1/SSMP
  Not affiliated with Team Cherry.
