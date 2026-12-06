<img src="src/FlowHealthRepairCenter/icon.png" width="80" alt="Flow Health & Repair Center icon" align="right" />

# Flow Health & Repair Center (FHRC)

[![build](https://github.com/AB27-Dan/FlowHealthRepairCenter/actions/workflows/build.yml/badge.svg)](https://github.com/AB27-Dan/FlowHealthRepairCenter/actions/workflows/build.yml)

An [XrmToolBox](https://www.xrmtoolbox.com/) tool for Power Automate cloud flows in Dataverse / Dynamics 365. It explains exactly why a flow is broken, shows every flow affected by a connection reference, and safely repairs what can be repaired.

**Dashboard → Audit → Explain → Plan → Preflight → Approve → Execute → Verify → Report**

The tool starts **read-only**. Nothing is ever changed unless you turn on repair mode, run preflight, tick each change, and confirm the target environment.

By **Abhishek Bhansali**, [365solution](https://www.365solution.dk/).

## Install and get started

1. Open XrmToolBox (1.2025.10.74 or newer) and go to **Tool Library**.
2. Search for **Flow Health** and click **Install**.
3. Connect to a Dataverse / Dynamics 365 environment and open **Flow Health & Repair Center**.
4. The **Dashboard** opens first and loads automatically. Click **Run audit** to check flows and connection references.
5. Optional: choose **Power Platform → Sign in (device code)** to add connection health and run history from the Power Automate API.

## Features

| Area | What it does |
|---|---|
| Dashboard | The first screen, loaded automatically on connect and built to be read in seconds: **one verdict line** ("3 flows need attention now" or "All flows healthy"), **four numbers** (flows needing attention, failed runs, success rate, flows switched on), the **Needs attention** list (one row per flow, in plain language: what's wrong and what to do; double-click to open), **Recent failures** with errors translated into plain language, and two small charts (runs over time, flows with most failures). It finds flows **suspended by a data policy (DLP)** or **by Power Automate**, flows **turned off after failures**, failing flows, connection problems from the last audit, and flows whose owner left. Run history comes from the Dataverse **FlowRun** table (no sign-in), with a Power Automate API sample as fallback. See [docs/FLOW-ISSUES.md](docs/FLOW-ISSUES.md). |
| Bulk on/off | Pick a solution, load its flows, filter by name (e.g. "DEPRECATED"), tick flows, and turn them on or off. It uses the same preflight, approval, verification and execution report as repair. Child flows are turned on before the flows that call them, and parents are turned off first. Preflight warns about child flows that would stay off. |
| Audit | Inventories cloud flows (all, or one solution) and connection references, parses each flow definition, and runs the audit rules below. Every finding has evidence and a status: Confirmed, Unverified or NotChecked. |
| Connection health | After a Power Platform sign-in, reads connection statuses from the Power Apps API (user or admin scope). Broken, deleted or invisible connections become findings. Health that wasn't checked is never shown as healthy. |
| Run history | Recent runs of the selected flow, with errors. "Open in Power Automate" link. |
| Repair | Rebind a connection reference to another connection, or turn flows on and off. Preflight checks run against live data, then you approve explicitly. Each change is applied one at a time, re-read and verified, and recorded in an execution report. Rollback plans can be created from any execution. |
| Triggers | Every Dataverse trigger registration (the hidden `callbackregistration` row behind "When a row is added, modified or deleted") with its flow, table, event, scope and owner, and whether that owner is disabled, unlicensed or in administrative mode. Shows On flows without a registration and duplicates, filters by owner (useful when someone leaves) and gives the fix steps and Web API queries. The dashboard also flags flows that are On but didn't run while their table got new rows. Reading registrations usually needs the System Administrator role. See [docs/FLOW-ISSUES.md](docs/FLOW-ISSUES.md) section 6. |
| Compare | Load a snapshot exported from another environment (e.g. UAT) and list the differences from the current one (FHRC007). |
| Reports | Findings and inventory (CSV), audit snapshot (JSON), repair plan (JSON), execution report (JSON/CSV), differences (CSV). They never contain flow definitions, tokens or callback URLs, and CSVs are protected against formula injection. |

## Audit rules

| Rule | Condition | Severity |
|---|---|---|
| FHRC001 | Flow uses a connection reference that does not exist | Critical |
| FHRC002 | Connection reference has no connection bound | High |
| FHRC003 | Reference connector differs from the connector the flow expects | High |
| FHRC004 | Bound connection is in error, or deleted (admin scope) | Critical |
| FHRC005 | Flow is off (Info) or suspended (Warning) | Info / Warning |
| FHRC006 | Flow owner is a disabled user | Warning |
| FHRC007 | Differs from a baseline snapshot (Compare tab) | varies |
| FHRC008 | Connection reference not used by any cloud flow (all-flows scope only) | Info |
| FHRC009 | Flow definition missing or not parseable | Warning |
| FHRC010 | Connection not visible to the signed-in account, so its status is unknown | Unknown |
| FHRC011 | Repair would change a reference shared by several flows (preflight) | Warning |
| FHRC013 | Connector bound to an embedded connection instead of a reference | Warning |
| FHRC014 | Flow uses an inactive connection reference | High |
| FHRC015 | Connector entry the parser does not recognise | Unknown |
| FHRC016 | Flow is On with a Dataverse trigger, but no trigger registration exists (Warning, unverified, when older-format registrations on the table might belong to it) | Critical / Warning |
| FHRC017 | Trigger registration owned by a disabled user | Critical |
| FHRC018 | Trigger registration owned by an unlicensed or administrative account | High |
| FHRC019 | More than one trigger registration for the same flow (runs twice) | Warning |
| FHRC020 | Trigger scope is User (only one user's rows start the flow) | Info |
| FHRC021 | Trigger condition that can never be true | High |
| FHRC022 | Flow owner has no licence in the environment (unverified) | Warning |

FHRC012 (connector blocked by DLP policy) is reserved.

## Repair safety model

- **Only two changes are possible.** Set `connectionreference.connectionid`, or turn a cloud flow on or off. Both go through `DataverseRepairGateway`, the only class that writes. Flow definitions are never edited.
- **Preflight (read-only)** checks each item: same organization as the audit, target still exists, unchanged since the audit, not a no-op, compatible connector, target connection usable, write privilege, and impact on other flows. A failed check **blocks** the item. A required check that couldn't run means **manual intervention required**.
- **Approval:** nothing is pre-selected. You tick each item and confirm the environment.
- **Execution:** items run one at a time. Each is re-read and compared with the approved state; if it changed, it's skipped. The write happens once and is then verified by re-reading. If the outcome is unclear the item is marked **Uncertain** and never retried.
- **Unverified targets:** an option lets items whose target connection couldn't be health-checked become Ready. It's off by default and recorded in the execution report.

## Power Platform sign-in

Connection health and run history use the Power Platform management APIs. These need their own token: the XrmToolBox Dataverse connection can't be reused. Sign-in uses the OAuth device code flow, and tokens are kept **in memory only**. They're discarded on sign-out, on a connection change, and when the tool closes.

- **Settings → Client (application) id.** The default is Microsoft's public Azure PowerShell client, which the Power Apps admin PowerShell module also uses. If your tenant blocks it, register your own public client app with delegated permissions for *PowerApps Service* and *Power Automate*, and enter its id and your tenant.
- **Settings → Use admin scope** lists every connection in the environment, which requires a Power Platform or environment admin role. Without it, only connections visible to you are checked; the rest are reported as *not visible* (FHRC010).

## Permissions

| Operation | Needs |
|---|---|
| Audit | Read: Process (workflow), Connection Reference, Solution, Solution Component, User |
| Connection health | Power Platform sign-in; admin scope needs a Power Platform or environment admin role |
| Run history | Power Platform sign-in with access to the flow |
| Dashboard run statistics | Read on the FlowRun table (run history in Dataverse must be enabled for the environment); otherwise a Power Platform sign-in for the API fallback |
| Rebind a reference | Write on Connection Reference, plus access to the target connection |
| Turn a flow on or off | Write on Process, plus ownership or admin rights on the flow, and working connections (to turn on) |

## Build

Requirements: Windows, Visual Studio 2022 with the *.NET desktop development* workload, the .NET Framework 4.8 targeting pack, and XrmToolBox.

1. Open `FlowHealthRepairCenter.sln` and restore NuGet packages (`XrmToolBoxPackage` 1.2025.10.74).
2. Build in **Debug**. The build copies `FlowHealthRepairCenter.dll` to `%APPDATA%\MscrmTools\XrmToolBox\Plugins`. Close XrmToolBox first. To use another folder, set `XrmToolBoxPluginsPath` in `Directory.Build.props`.
3. Start XrmToolBox and open **Flow Health & Repair Center**.

Only `FlowHealthRepairCenter.dll` needs deploying. Everything else it uses ships with XrmToolBox. Every CI run also publishes the built DLL as a build artifact.

Tests: `dotnet test` or Test Explorer. The xUnit tests cover the parser, rules, repair engine, dashboard statistics, child-flow ordering, management clients, sign-in, compare and reports, without needing Dataverse. Manual and release testing is described in **[docs/TEST-PLAN.md](docs/TEST-PLAN.md)**; the problems the dashboard recognises are in **[docs/FLOW-ISSUES.md](docs/FLOW-ISSUES.md)**.

## Project layout

```
src/FlowHealthRepairCenter/
  FlowHealthPlugin.cs          XrmToolBox entry point (MEF export + metadata)
  Core/Models/                 Flows, references, findings, snapshot, connection health
  Core/Parsing/                Flow definition (clientdata) parser
  Core/Audit/                  Audit engine and rules
  Core/Repair/                 Planner, preflight, executor, gateway interface
  Core/Compare/                Snapshot comparer
  Dataverse/                   Read-only repositories, audit service, repair gateway (the only writer)
  Management/                  Device code sign-in, retrying HTTP client, connections and runs APIs
  Reporting/                   CSV / JSON export and snapshot import
  UI/                          Control (partial classes per area), dialogs, settings, grid rows
tests/FlowHealthRepairCenter.Tests/   xUnit tests with in-memory gateway and HTTP fakes
docs/TEST-PLAN.md              Test plan
docs/FLOW-ISSUES.md            Common flow problems and how the tool detects them
```

## Known limitations

- Canvas apps that use a connection reference aren't analysed. Preflight states this.
- Changing *which* reference a flow uses requires editing the flow definition, which the tool doesn't do.
- The Power Apps / Power Automate management endpoints used for health and run history aren't formally versioned for third-party use. If they fail, health is reported as *Not checked*.
- The FlowRun table only records solution flows, keeps 28 days by default, and Microsoft documents it as not fully lossless. The dashboard says which source it used and marks counts as a lower bound when the row limit is reached.
- Connection-reference changes reach flows asynchronously. The tool verifies the reference row; confirm in run history that the flow runs.

## Publishing to XrmToolBox

The package is defined in `src/FlowHealthRepairCenter/FlowHealthRepairCenter.nuspec` and follows the XrmToolBox tool rules: tags start with `XrmToolBox`, it depends on `XrmToolBox` 1.2025.10.74, and it contains only `FlowHealthRepairCenter.dll` under `lib/net48/Plugins`.

1. **Set the version.** Raise `<Version>` in `FlowHealthRepairCenter.csproj` for every release (format `1.YYYY.M.N`, e.g. `1.2026.11.1`). The assembly and package versions are both taken from it; XrmToolBox uses it to offer updates.
2. **Build the package.** Every CI run uploads it as the `FlowHealthRepairCenter-nupkg` artifact. To build it locally instead:
   ```
   dotnet build FlowHealthRepairCenter.sln -c Release -p:DeployToXrmToolBox=false
   dotnet pack src/FlowHealthRepairCenter/FlowHealthRepairCenter.csproj -c Release --no-build -o nupkg
   ```
3. **Publish to nuget.org.** Upload the `.nupkg` at nuget.org → Upload, or run `dotnet nuget push nupkg/FlowHealthRepairCenter.<version>.nupkg --api-key <your key> --source https://api.nuget.org/v3/index.json`.
4. **Register once on XrmToolBox.** Wait until nuget.org has finished indexing the package, then enter the package ID `FlowHealthRepairCenter` at https://www.xrmtoolbox.com/plugins/new/. After an administrator approves it, it appears in the Tool Library; later versions published to nuget.org show up as updates automatically.

The package uses `<iconUrl>` pointing at `icon.png` in this public repository (pinned to a commit, because nuget.org copies the icon only once and never picked it up from the `main` URL) instead of an embedded `<icon>`: nuget.org serves embedded icons as `application/octet-stream`, and the XrmToolBox portal rejects that with "Logo Url is not valid". NuGet's NU5048 deprecation warning for `iconUrl` is expected. The project URL is this repository, whose README documents the tool, as the XrmToolBox portal requires.

## Publisher

Flow Health & Repair Center is developed by **Abhishek Bhansali** at **[365solution](https://www.365solution.dk/)** — www.365solution.dk.

## License

MIT. See [LICENSE](LICENSE).
