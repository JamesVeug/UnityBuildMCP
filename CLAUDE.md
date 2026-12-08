# CLAUDE.md

The shared core of the game harnesses (README.md). This branch, `main`, has no game in it and does not build on its own: a
game branch's projects compile `Core/` against that game's assemblies.

- **Commits go straight to the branch checked out** (no feature branches), as the user asked for TOTS_MCP.
- A change here is a change to every game's harness: merge `main` into each game branch (`tales_of_the_shire`, `against_the_storm`), build each, and say
  for which game it was run in the game.
- Nothing of any one game goes in `Core/`: no game namespace, type, route or path. A game's need becomes a seam (README, The
  seams a game supplies).
- Keep `Core/` to what both games' Unity versions and .NET Framework 4.8 (plugin) / net9.0 (bridge) have.
