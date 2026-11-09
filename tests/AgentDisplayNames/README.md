# Agent display names

CPU-only reflection checks call the production `AgentDisplayNames` methods in a supplied app DLL. They do not launch Studio or allocate a scene/GPU. Build the app first, then this runner:

```powershell
dotnet build tests/AgentDisplayNames/AgentDisplayNames.csproj -c Release
dotnet tests/AgentDisplayNames/bin/Release/net10.0-windows/AgentDisplayNames.dll <app.dll>
```

Optionally supply an exact replay's `match-data.json` and a new output report path to audit its entire roster, events, and explicit timeline labels:

```powershell
dotnet tests/AgentDisplayNames/bin/Release/net10.0-windows/AgentDisplayNames.dll <app.dll> <match-data.json> <new-report.json>
```

The new mappings were checked on 2026-11-09:

- `Paprika` → `Hush`: [Riot-hosted VALORANT Wiki](https://wiki.playvalorant.com/en-us/Hush), corroborated by the public name on [Riot's agent page](https://playvalorant.com/en-us/agents/hush/).
- `BountyHunter` → `Fade`: [Riot-hosted VALORANT Wiki](https://wiki.playvalorant.com/en-us/Fade).
- The [community game-data API](https://valorant-api.com/v1/agents?isPlayableCharacter=true) independently pairs each `developerName` and `/Characters/<codename>/` asset path with those `displayName` values. This API is not Riot's official API.

The regression fixtures also cover all pre-existing mappings, unknown future codenames, explicit/custom names, missing display names, native asset paths, token boundaries, identity preservation, and idempotence. These are presentation checks, not evidence of rendered character or animation parity.
