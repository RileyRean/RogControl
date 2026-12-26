# Standby memory core

The code that reads and cleans Windows' standby memory. RogControl and the standalone cleaner compile the same files, so a fix here reaches both.

- `Core/`: no window, no settings file and no RogControl class. An app connects through `Core/StandbyHost.cs`: its settings (`IStandbySettings`), the running games (`IStandbyGames`) and where log lines go (`StandbyLog`).
- `Tests/`: the tests of the parts that need no Windows. Both apps run them.

Keep it that way: what only one app needs belongs in that app. The code needs .NET 10, administrator rights and no packages.
