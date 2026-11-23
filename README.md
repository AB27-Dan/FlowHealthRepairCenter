# Flow Health & Repair Center (FHRC)

An [XrmToolBox](https://www.xrmtoolbox.com/) tool that audits Power Automate cloud flows and their connection references in a Dataverse / Dynamics 365 environment, and explains exactly why a flow is broken.

**Version 0.1 is read-only.** It never creates, updates or deletes anything. Repair features (safe connection-reference rebinding) come in a later version, behind preflight checks and explicit approval.

## What v0.1 does

- Inventories every cloud flow (`workflow` rows with `category = 5`, `type = 1`), or only the flows in one solution.
- Loads all `connectionreference` rows and parses each flow definition (`clientdata`) to see which connectors it uses and how they're bound.
- Runs independent audit rules (below). Every finding comes with evidence, a severity and a status: Confirmed, Unverified or NotChecked.
- Lets you search and filter by severity, and gives you three views: flows with their details, connection references with usage counts, and all findings.
- Exports findings (CSV), the flow inventory (CSV) and the full audit snapshot (JSON). Reports never include flow definitions, so trigger callback URLs and other secrets inside `clientdata` can't leak.

Connection *health* (whether a bound connection still works) is shown as **Not checked**. That check needs the Power Platform management API, which isn't covered by the XrmToolBox Dataverse connection. A missing check is never reported as healthy.

## Audit rules

| Rule | Condition | Severity |
|---|---|---|
| FHRC001 | Flow uses a connection reference that does not exist | Critical |
| FHRC002 | Connection reference has no connection bound | High |
| FHRC003 | Reference connector differs from the connector the flow expects | High |
| FHRC005 | Flow is off (Info) or suspended (Warning) | Info / Warning |
| FHRC006 | Flow owner is a disabled user | Warning |
| FHRC008 | Connection reference not used by any cloud flow (full-environment scope only) | Info |
| FHRC009 | Flow definition missing or not parseable (connector checks skipped) | Warning |
| FHRC013 | Connector bound to an embedded connection instead of a connection reference | Warning |
| FHRC014 | Flow uses an inactive connection reference | High |
| FHRC015 | Connector entry the parser does not recognise | Unknown |

These IDs are reserved for later versions: FHRC004 (connection confirmed unusable), FHRC007 (differs from environment baseline), FHRC010 (health not verifiable), FHRC011 (shared-reference impact) and FHRC012 (connector blocked by DLP policy).

## Build

Requirements: Windows, Visual Studio 2022 with the *.NET desktop development* workload, the .NET Framework 4.8 targeting pack, and XrmToolBox installed.

1. Open `FlowHealthRepairCenter.sln`.
2. Restore NuGet packages. The plugin references `XrmToolBoxPackage` 1.2025.10.74, which brings XrmToolBox.Extensibility, McTools.Xrm.Connection and the Dataverse SDK.
3. Build in **Debug**. The build copies `FlowHealthRepairCenter.dll` to `%APPDATA%\MscrmTools\XrmToolBox\Plugins`. Close XrmToolBox first, because it locks plugin DLLs. To use another folder, set `XrmToolBoxPluginsPath` in `Directory.Build.props`.
4. Start XrmToolBox, open **Flow Health & Repair Center**, connect to an environment, pick a scope and click **Run audit**.
5. To debug, set the plugin project's debug target to *Executable*, pointing at your `XrmToolBox.exe`, then press F5.

Only `FlowHealthRepairCenter.dll` needs deploying. Everything else it uses ships with XrmToolBox.

Run the tests with Test Explorer or `dotnet test`. They cover the definition parser, every audit rule and CSV/JSON export, and need no Dataverse connection.

## Required privileges

The connected user needs read access to Process (`workflow`), Connection Reference, Solution, Solution Component and User. System Customizer or System Administrator covers this. Flows that the user can't read are reported as *definition could not be retrieved*, not as healthy.

## Project layout

```
src/FlowHealthRepairCenter/
  FlowHealthPlugin.cs          XrmToolBox entry point (MEF export + metadata)
  UI/                          Audit screen (WinForms, built in code), grid rows
  Core/Models/                 Flow, reference, finding and snapshot models
  Core/Parsing/                Flow definition (clientdata) parser
  Core/Audit/                  Audit engine, context and rules
  Dataverse/                   Paged read-only repositories and the audit service
  Reporting/                   CSV / JSON export with formula-injection protection
tests/FlowHealthRepairCenter.Tests/   xUnit tests (no Dataverse needed)
```

The plugin ships as a single assembly on purpose. A separate Core assembly would have to be deployed and resolved alongside other XrmToolBox tools, so instead it's kept apart by namespace. Rules and the parser don't depend on WinForms or the Dataverse SDK.

## Roadmap

- **v0.2:** connection-health adapter (Power Automate management API with MSAL), "open in Power Automate" links, saved settings.
- **v0.3:** repair planning (dry run, impact on shared references, approval) and safe connection-reference rebinding with verification and an execution report.
- **v0.4:** comparison between environments (DEV / UAT / PROD) and a baseline file.

Changing which reference a flow uses (editing the definition) stays out of scope until there is a supported API for it.

## Publishing to XrmToolBox

Pack the plugin as a NuGet package that follows the XrmToolBox tool guidelines (tag `XrmToolBox`, dependency on `XrmToolBox` with a minimum version, plugin DLL under `lib/net48/Plugins`). Publish it to nuget.org and submit it through the XrmToolBox tool library. Before submitting, replace the `ExportMetadata` icons if you want your own branding. You can also add `IGitHubPlugin` and `IHelpPlugin` to the control once the repository is public.

## License

MIT. See [LICENSE](LICENSE).
