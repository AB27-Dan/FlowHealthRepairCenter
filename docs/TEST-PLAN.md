# Flow Health & Repair Center: Test Plan

| | |
|---|---|
| Product | Flow Health & Repair Center (FHRC), XrmToolBox tool |
| Version under test | 1.0 (branch `feature/full-tool`) |
| Owner | Repository maintainer |
| Status | Draft for first release |

## 1. Purpose and scope

This plan describes how to prove that FHRC:

1. Finds and correctly explains broken or risky Power Automate cloud flows and connection references.
2. **Never changes an environment unless the user has turned on repair mode, run preflight and explicitly approved each change.**
3. Applies approved changes safely: one at a time, against the right environment, with verification and a complete audit trail.
4. Installs, runs and stays responsive inside XrmToolBox for environments with 1,000+ flows.

**In scope:** dashboard, bulk on/off by solution, audit (rules FHRC001–FHRC022), trigger registrations and silent flows, connection health, run history, repair planning, preflight, approval, execution, rollback, environment compare, exports, settings, sign-in, packaging.

**Out of scope:** editing flow definitions (deliberately not supported), canvas app analysis, DLP rule FHRC012 (reserved), on-premises Dynamics 365.

## 2. Test levels

| Level | What | How | When |
|---|---|---|---|
| Unit (automated) | Parser, audit rules, repair planner/preflight/executor, management API clients, sign-in, compare, reports | xUnit on .NET Framework 4.8, run by GitHub Actions (`.github/workflows/build.yml`) on every push and PR | Every commit. A red build blocks merging. |
| Integration (manual) | Real Dataverse + Power Platform APIs, using the fixture solution (section 4) | Test cases in section 6 | Before every release; on API-related changes |
| UI / usability (manual) | Layout, scaling, responsiveness, dialogs | Section 6.12 | Before every release |
| Non-functional | Performance, security, resilience | Sections 6.13–6.15 | Before every release |
| Acceptance | Release checklist | Section 9 | Release candidate |

## 3. Test environments and accounts

Never run repair tests in production. Use two non-production environments with Dataverse:

| Environment | Use |
|---|---|
| **FHRC-TEST-A** | Main environment: fixtures, audit, repair |
| **FHRC-TEST-B** | Second environment: compare, wrong-environment protection |
| **FHRC-PERF** (optional) | 1,000+ generated flows for performance |

| Account | Roles | Used for |
|---|---|---|
| `fhrc.admin` | System Administrator, Power Platform administrator | Admin-scope health, all repair paths |
| `fhrc.customizer` | System Customizer | Typical maker; user-scope health |
| `fhrc.reader` | Basic User + read on Process and Connection Reference | Read-only audit, privilege failures |
| `fhrc.owner` | Basic User, later **disabled** | Owns the fixture flow for FHRC006 |

Client matrix: latest XrmToolBox release, plus the previous one. Windows 10 and 11. Display scaling at 100%, 150% and 200%.

## 4. Test data: fixture solution

Create an unmanaged solution **`FHRCTestFixtures`** in FHRC-TEST-A containing the items below. Some broken states can't be created through the maker UI. For those, the solution file must be edited before import. If the platform refuses the import, the case is covered by the listed automated test only, and that has to be recorded in the test report.

| ID | Item | Setup | Expected rule |
|---|---|---|---|
| F01 | Flow "FX Healthy" | Office 365 Outlook via reference `fhrc_o365_ok`, bound to a working connection, on | none |
| F02 | Flow "FX Missing Ref" | Edit the solution file so the flow points at `fhrc_does_not_exist`, then import | FHRC001 Critical |
| F03 | Flow "FX Unbound" | Uses `fhrc_unbound`, imported without a connection | FHRC002 High |
| F04 | Flow "FX Mismatch" | Edit the solution file: reference `fhrc_mismatch` has connector SharePoint, flow expects Outlook | FHRC003 High |
| F05 | Flow "FX Broken Conn" | Reference `fhrc_broken` bound to a connection whose owner's credentials were revoked (or delete the connection) | FHRC004 Critical (Error, or NotFound with admin scope) |
| F06 | Flow "FX Off" | Healthy, turned off | FHRC005 Info |
| F07 | Flow "FX Suspended" | Block its connector with a DLP policy in TEST-A until the flow is suspended | FHRC005 Warning |
| F08 | Flow "FX Disabled Owner" | Owned by `fhrc.owner`, then disable that user | FHRC006 Warning |
| F09 | Reference `fhrc_unused` | Not used by any flow | FHRC008 Info (all-flows scope only) |
| F10 | Flow "FX Embedded" | Non-solution flow created in My flows with a direct connection | FHRC013 Warning |
| F11 | Reference `fhrc_inactive` | Used by "FX Inactive Ref", then deactivate the reference | FHRC014 High |
| F12 | Reference `fhrc_shared` | Used by three flows "FX Shared 1–3" | FHRC011 impact warning in preflight |
| F13 | Reference `fhrc_hidden` | Bound to a connection owned by `fhrc.admin` and not shared | FHRC010 Unknown with user scope as `fhrc.customizer` |
| F14 | Spare connections | Two working Outlook connections, not bound | Rebind targets |
| F15 | Flow "FX Note Trigger" | Solution flow, Dataverse trigger "When a row is added" on Note (annotation), scope Organization; turned on by `fhrc.trigger`, then remove that user's licence and set access mode Administrative | FHRC018 High; dashboard "Not triggering" after notes are added |
| F16 | Flow "FX Trigger Disabled" | Like F15, turned on by `fhrc.leaver`, then disable that user | FHRC017 Critical |
| F17 | Flow "FX No Registration" | Like F15; with the flow On, delete its callbackregistration row | FHRC016 Critical |
| F18 | Flow "FX Never" | Any trigger with trigger condition `@false` | FHRC021 High |
| F19 | Flow "FX Mine Only" | Dataverse trigger with scope User | FHRC020 Info |

Export a snapshot of TEST-A, import the same solution into TEST-B, then change TEST-B on purpose: turn one flow off, remove `fhrc_unused`, unbind `fhrc_shared`. This gives known differences for the compare tests.

## 5. Automated tests (CI)

| Area | Test class | Covers |
|---|---|---|
| Definition parser | `FlowDefinitionParserTests` | Solution, embedded, missing api name, no connectors, malformed or absent JSON, non-string values |
| Audit rules | `AuditEngineTests` | FHRC001–003, 005, 006, 008, 009, 013, 014; case-insensitive lookup; de-duplication; ordering; a failing rule doesn't hide others |
| Health | `ManagementTests` | Connection parsing (Connected, Error, no status); admin vs user scope; FHRC004/FHRC010; rules silent without a health check |
| Management HTTP | `ManagementTests` | 429 with Retry-After; give up after max attempts; 403 not retried; token never in error messages |
| Sign-in | `ManagementTests` | Device code polling; token cache; refresh for another resource; declined sign-in; v1 scope format |
| Repair planner | `RepairEngineTests` | Candidate filtering and ordering; impact list; one item per target; rollback plan |
| Preflight | `RepairEngineTests` | Ready path; changed since audit; other organization; connector mismatch; broken target; no write access; unverified target (manual vs allowed); turn on blocked by findings; turn off advisory |
| Executor | `RepairEngineTests` | Single write and verification; no approval means no write; non-Ready never runs; changed after approval; wrong organization; failed write; write error but applied; unconfirmed means Uncertain with no retry; cancellation |
| Compare | `CompareAndReportTests` | No false positives on connection ids; missing, extra and changed flows/references; severity ranking |
| Needs attention and error catalog | `AttentionTests` | Plain-language error titles for common codes; nested JSON errors unwrapped; DLP and platform suspension; failing, recently failed and turned-off-after-failure flows; audit connection problems; disabled owners; one row per flow; ordering |
| Dashboard and bulk | `DashboardAndBulkTests` | Run status normalisation; outcome counts and success rate; scope and period filtering; daily and hourly buckets; top failing flows; recent failures; child-flow detection in nested scopes; children-first / parents-first ordering; child-flow preflight warnings; execution order |
| Reports | `ReportExporterTests`, `CompareAndReportTests` | CSV escaping and formula-injection guard; no definitions in JSON; snapshot round trip; execution report contents |

**CI gate:** build and all tests must pass on `windows-latest`. Download the plugin DLL from the run's artifacts to test the PR build manually.

## 6. Manual test cases

Priority: **P1** blocks release, **P2** should pass, **P3** nice to have. "Auto" means the same rule logic is also covered in CI.

### 6.1 Installation and start-up (INS)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| INS-01 | Copy `FlowHealthRepairCenter.dll` to the XrmToolBox Plugins folder and start XrmToolBox | Tool listed with icon, name and description | P1 |
| INS-02 | Open the tool without a connection | Screen loads; badge shows READ-ONLY; "Not connected"; no error dialog | P1 |
| INS-03 | Open the tool with an existing connection | Solutions load automatically; environment name, URL and environment id shown | P1 |
| INS-04 | Install alongside 20+ other popular tools | No assembly conflicts; other tools still open | P2 |
| INS-05 | Start on the previous XrmToolBox version | Loads, or fails with a clear XrmToolBox message (document the minimum version) | P2 |

### 6.2 Environment and connection (ENV)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| ENV-01 | Switch the XrmToolBox connection from TEST-A to TEST-B after an audit | Grids, plan, executions and metrics cleared; repair mode off; signed out of Power Platform | P1 |
| ENV-02 | Click Run audit while not connected | XrmToolBox asks for a connection, then runs the audit | P2 |
| ENV-03 | Connect to an org where the environment id isn't exposed | Health shows "environment id is unknown (set it in Settings)"; setting the override fixes it | P2 |

### 6.3a Dashboard (DASH)

Prerequisites: run history in Dataverse enabled for FHRC-TEST-A; let the fixture flows run for at least a day, with some runs failing on purpose (FX Broken Conn, plus a flow with a "Terminate: Failed" action).

| ID | Steps | Expected | Pri |
|---|---|---|---|
| DASH-01 | Open the tool with a connection | Dashboard tab shown first and loaded automatically; source label says "Dataverse FlowRun table" | P1 |
| DASH-02 | Compare the tiles with Power Automate run history for the same 7 days | Failed and total run counts match the portal, within the documented FlowRun gaps; success rate = succeeded / (succeeded + failed) | P1 |
| DASH-03 | Switch period to 24 hours, 14 and 28 days | Charts redraw; 24 hours uses hourly bars; empty days and hours still appear on the axis | P2 |
| DASH-04 | Hover bars, segments and tiles | Tooltips show date, count and outcome; tile tooltip repeats value and status | P2 |
| DASH-05 | Click a bar in "Top failing flows" | Audited flow: Flows tab opens on it. Not audited: offer to open it in Power Automate | P2 |
| DASH-06 | Double-click a recent failure | That run opens in Power Automate | P2 |
| DASH-07 | Run an audit, then look at the dashboard | Audit findings and Connections tiles and the health bar are filled; they show "Not audited" for a different scope | P1 |
| DASH-08 | Environment with run history in Dataverse turned off, not signed in | Notice explains it's turned off and suggests sign-in; flow state tiles still show | P1 |
| DASH-09 | Same environment, signed in | Falls back to "Power Automate API (sample)"; notice states the sample size | P2 |
| DASH-10 | Set "Maximum runs to read" to 1,000 on a busy environment | Counts show "+" and the notice says they're a lower bound | P2 |
| DASH-11 | Turn off "Load dashboard on connect" | No automatic load; Refresh still works | P3 |
| DASH-12 | Every status color | Always shown with a word or icon (Healthy, Failures, Critical...), never color alone | P2 |
| DASH-13 | Open the dashboard on an environment with failing and healthy flows | One verdict line, four tiles, Needs attention list and two charts; no header audit numbers on the Dashboard tab | P1 |
| DASH-14 | Suspend a fixture flow with a DLP policy | Needs attention shows it as **Critical "Suspended by a data policy (DLP)"**, with the reason text if Power Automate recorded one | P1 |
| DASH-15 | A flow that failed several times in the period and is now off | Listed as **High "Turned off after failures"**, with the last error explained | P1 |
| DASH-16 | A flow whose latest runs fail with an expired connection | **Critical "Failing: sign-in expired"** (or connection problem); "What to do" says to re-authenticate | P1 |
| DASH-17 | Run an audit of the same scope, then check the list | Connection problems (FHRC001/002/003/004/014) appear; the verdict line says the audit is included | P1 |
| DASH-18 | Select rows in Needs attention and Recent failures | The detail box explains the problem and what to do; nested JSON errors show the inner message, not the "ActionFailed" wrapper | P2 |
| DASH-19 | Flow owned by a disabled user, flow on | **Warning "Owner account is disabled"** | P2 |
| DASH-20 | Environment where nothing failed | Green verdict "All flows healthy..." and "nothing to do" | P2 |

### 6.3b Bulk on/off (BULK)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| BULK-01 | Choose `FHRCTestFixtures`, click Load flows | Only that solution's flows; state, health, child flows and callers shown; nothing changed | P1 |
| BULK-02 | Filter "DEPRECATED", then Tick shown | Only matching flows ticked; the count updates immediately | P1 |
| BULK-03 | Turn OFF ticked while not in repair mode | Asked to turn on repair mode; refusing does nothing | P1 |
| BULK-04 | Turn OFF ticked (repair mode) | Preflight runs; approval dialog lists the Ready items with nothing ticked; Tick all works; execution verified; grid reloads with new states | P1 |
| BULK-05 | Tick a parent and its child flow, Turn ON | Execution report shows the child before the parent; both on | P1 |
| BULK-06 | Tick only a parent whose child is off, Turn ON | Preflight warning names the child flow; activation may fail with the platform's message | P1 |
| BULK-07 | Turn OFF a child flow that an active parent calls | Advisory warning names the parent | P2 |
| BULK-08 | Tick flows that are already in the target state | They're left out, with a status message | P2 |
| BULK-09 | Turn ON a flow with FHRC001 | Item blocked; the other items still run | P1 |
| BULK-10 | 60+ flows in one go | UI stays responsive; cancel stops between items; report complete | P2 |

### 6.3c Triggers and silent flows (TRG)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| TRG-01 | Run audit as System Administrator on TEST-A | Triggers tab lists registrations with flow, table, event, scope, owner, owner status; tab title shows the problem count | P1 |
| TRG-02 | F15 | Row "Owner unlicensed or administrative" (High); FHRC018 with owner, state and registration date in evidence | P1 |
| TRG-03 | F16 | Row "Owner account is disabled" (Critical); FHRC017; flow owner itself is fine (no FHRC006) | P1 |
| TRG-04 | F17 | Row "Not registered" (Critical); FHRC016 Confirmed | P1 |
| TRG-05 | Turn F15 off and on as `fhrc.trigger` (still enabled) without deleting | Two registrations → "Duplicate registration" and FHRC019 | P2 |
| TRG-06 | Fix F15: off, delete registration, on as an active licensed user, re-audit | One registration, owner OK, no trigger findings | P1 |
| TRG-07 | Owner filter: choose `fhrc.leaver` | Only that account's registrations; "Copy query" puts the Web API query on the clipboard | P2 |
| TRG-08 | Run audit as a user without read access to callbackregistration | Audit completes; Triggers tab and dashboard say "not checked"; no FHRC016–019 | P1 |
| TRG-09 | Audit, then dashboard (7 days) with F15 broken and 5 new notes | Needs attention: Critical "Not triggering: trigger owned by an unlicensed or administrative account", explanation with the note count | P1 |
| TRG-10 | Dashboard without an audit of the same scope | No silent-flow items; source tooltip says to run an audit first | P2 |
| TRG-11 | Dashboard when runs come from the Power Automate API | Silent-flow check skipped with a note | P2 |
| TRG-12 | F18, F19 | FHRC021 High; FHRC020 Info (hidden with "Issues only") | P2 |
| TRG-13 | Flow details of F15 | Shows the Dataverse trigger (table, event, scope, filter), registration owner and trigger conditions | P2 |
| TRG-14 | Table with more than 50,000 new rows | Count shown as "at least 50,000"; no error | P3 |

### 6.3 Audit (AUD)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| AUD-01 | Scope: all flows. Run audit on TEST-A | Every fixture flow listed; findings match the "Expected rule" column in section 4 (Auto) | P1 |
| AUD-02 | Scope: `FHRCTestFixtures` | Only fixture flows; FHRC008 not reported; scope shown in the status bar | P1 |
| AUD-03 | Select each fixture flow | Connectors grid and findings panel show evidence, recommended action and status | P1 |
| AUD-04 | Check FX Healthy before sign-in | No findings, and the text says connection health was not checked | P1 |
| AUD-05 | Run audit as `fhrc.reader` | Audit completes; flows the user can't read are shown as "definition could not be retrieved", never as healthy | P1 |
| AUD-06 | Cancel an audit while definitions are loading | Status "Audit cancelled. Nothing was changed"; previous results unchanged | P1 |
| AUD-07 | Re-run an audit after changing a fixture | New results; any previous repair plan is discarded with a message | P2 |
| AUD-08 | Audit an environment with no cloud flows | Completes with 0 flows; no errors | P2 |
| AUD-09 | Flow names with commas, quotes, non-ASCII characters and a leading "=" | Shown correctly; exported correctly (see RPT-03) | P2 |

### 6.4 Filters and navigation (NAV)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| NAV-01 | Search by flow name, owner, solution, connector and reference name | List filters within 0.5 s; tab counts update | P2 |
| NAV-02 | Severity filter "High or worse" + "Issues only" | Only matching flows and findings | P2 |
| NAV-03 | Sort the Health and Severity columns | Sorted by seriousness, not alphabetically | P3 |
| NAV-04 | Double-click a finding | Flows tab opens with that flow selected; filters cleared if they hid it | P2 |

### 6.5 Power Platform sign-in and connection health (PP)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| PP-01 | Sign in as `fhrc.customizer`. Complete the device code in a browser | Dialog shows the code; after sign-in the header shows the account and "(user scope)" | P1 |
| PP-02 | Run audit after sign-in (user scope) | FX Broken Conn gets FHRC004; `fhrc_hidden` gets FHRC010 Unknown; FX Healthy shows "Connected" | P1 |
| PP-03 | Turn on admin scope as `fhrc.admin`. Re-audit | `fhrc_hidden` now checked; a deleted connection shows "Not found" with FHRC004 | P1 |
| PP-04 | Admin scope with a non-admin account | Audit completes; health note explains the failure; no health findings; nothing reported healthy | P1 |
| PP-05 | Cancel during the device code wait | "Sign-in cancelled"; still signed out | P2 |
| PP-06 | Decline consent or let the code expire | Clear error; still signed out | P2 |
| PP-07 | Sign out | Header shows "not signed in"; next audit has no health data | P2 |
| PP-08 | Change client id in Settings while signed in | Signed out automatically with a message | P2 |
| PP-09 | Custom app registration (own client id and tenant) | Sign-in and health work | P3 |

### 6.6 Run history and links (RUN)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| RUN-01 | Select a flow with failed runs, then Load recent runs | Runs listed with status, duration, trigger and error; "x runs, y failed" | P2 |
| RUN-02 | Load runs while not signed in | Message asks you to sign in; no error | P2 |
| RUN-03 | Change the selected flow while runs load | Results aren't shown for the wrong flow | P3 |
| RUN-04 | Open in Power Automate | Browser opens the flow's details page in the right environment | P2 |

### 6.7 Repair mode and planning (RP)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| RP-01 | Look for repair buttons in read-only mode | Plan buttons hidden; preflight and execute disabled | P1 |
| RP-02 | Turn on repair mode | Confirmation names the environment; badge shows REPAIR MODE | P1 |
| RP-03 | Plan a rebind for `fhrc_broken` (signed in) | Dialog lists only Outlook connections, Connected first, plus the impacted flows; item added as Planned | P1 |
| RP-04 | Plan a rebind when no other connection exists | Message explains how to get candidates; nothing added | P2 |
| RP-05 | Plan "turn on" for FX Off and "turn off" for FX Healthy | Two items; planning an already-on flow is skipped with a message | P1 |
| RP-06 | Plan the same reference twice with different targets | Only the latest item is kept | P2 |
| RP-07 | Remove an item; clear the plan | Removed or cleared after confirmation | P3 |

### 6.8 Preflight (PF)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| PF-01 | Run preflight on a valid rebind | Ready; every check listed; nothing changed in Dataverse (Auto) | P1 |
| PF-02 | Change the reference's connection in the maker portal after the audit, then run preflight | Blocked: "changed since the audit" (Auto) | P1 |
| PF-03 | Preflight as a user without write access | Blocked: write access (Auto) | P1 |
| PF-04 | Target connection not health-checked (not signed in) | Manual intervention required (Auto) | P1 |
| PF-05 | Tick "Allow unverified target connections" and accept the warning | Items reset to Planned; after preflight they're Ready; the option shows in the approval dialog and the report (Auto) | P1 |
| PF-06 | Shared reference `fhrc_shared` | Advisory FHRC011 warning lists all three flows | P1 |
| PF-07 | Plan "turn on" for FX Missing Ref | Blocked: fix FHRC001 first (Auto) | P1 |
| PF-08 | Audit by solution, then plan a rebind | Impact check warns that only the solution was analysed | P2 |

### 6.9 Approval and execution (EX)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| EX-01 | Open the approval dialog | Nothing ticked; Execute disabled until at least one item is ticked **and** the environment box is checked | P1 |
| EX-02 | Execute a Ready rebind | Succeeded; Observed = target; maker portal shows the new connection; FX Broken Conn runs after propagation | P1 |
| EX-03 | Execute "turn on" FX Off and "turn off" FX Healthy | Both Succeeded; states verified in the maker portal | P1 |
| EX-04 | Approve 1 of 3 Ready items | Only that item runs; the others are Skipped "Not approved" (Auto) | P1 |
| EX-05 | After approval and before execution, change the reference in the portal | Item Skipped "changed after approval"; no write (Auto) | P1 |
| EX-06 | Switch the XrmToolBox connection to TEST-B with a TEST-A plan | Plan cleared on switch. If execution is forced against another org, everything is Skipped (Auto) | P1 |
| EX-07 | Turn on a flow whose connection is broken | Failed with the platform's message; the flow stays off (Auto) | P1 |
| EX-08 | Cancel during a multi-item execution | The current item finishes and is verified; the rest are Skipped "Cancelled" (Auto) | P2 |
| EX-09 | Execution log | XrmToolBox log has one line per item with execution id and result | P2 |
| EX-10 | Leave repair mode with a Ready plan | Execute disabled; plan kept | P2 |

### 6.10 Rollback (RB)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| RB-01 | After EX-02, Executions tab, then Create rollback plan | Plan reverses the rebind; status Planned | P1 |
| RB-02 | Preflight the rollback (previous connection not health-checked) | Manual intervention required unless unverified targets are allowed (Auto) | P2 |
| RB-03 | Execute the rollback | Reference back on the original connection; verified | P2 |

### 6.11 Compare (CMP)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| CMP-01 | Export a snapshot from TEST-A. Audit TEST-B. Load the snapshot as baseline | The planned differences (section 4) appear with the right severity; connection ids aren't reported as differences (Auto) | P1 |
| CMP-02 | Baseline with a different scope | Warning about different scopes | P2 |
| CMP-03 | Load a non-snapshot JSON file | Clear error; nothing changes | P2 |
| CMP-04 | Re-run the audit with a baseline loaded | Comparison refreshes automatically | P3 |

### 6.12 Reports and export (RPT)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| RPT-01 | Export findings, inventory, snapshot, plan, execution JSON/CSV and differences | All files created; CSVs open in Excel with correct columns and non-ASCII text | P1 |
| RPT-02 | Search every export for "clientdata", "access_token", "Bearer", "sig=" and "logic.azure.com" | No matches | P1 |
| RPT-03 | Open the CSV of AUD-09 in Excel | Leading "=" shows as text (prefixed with '), never as a formula (Auto) | P1 |
| RPT-04 | Execution report | Has execution id, plan id, snapshot id, org id, user, UTC times, tool version, before/requested/observed per item, and the unverified-targets flag | P1 |

### 6.13 UI and display (DSP)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| DSP-01 | 1920×1080 at 100%, 150% and 200% scaling | No clipped toolbars or overlapping controls; grids use the full window | P2 |
| DSP-02 | Resize the XrmToolBox window to 1280×720 | Toolbar overflows into the chevron menu; still usable | P3 |
| DSP-03 | Keyboard only: tab through toolbar, grids and dialogs | Every action reachable; Esc closes dialogs | P3 |
| DSP-04 | Dark Windows high-contrast theme | Text readable; severity colours visible | P3 |

### 6.14 Security (SEC)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| SEC-01 | After sign-in, inspect the XrmToolBox settings folder and logs | No tokens or refresh tokens on disk | P1 |
| SEC-02 | Close the tool, reopen | Signed out; sign-in required again | P1 |
| SEC-03 | Watch network traffic during an audit (Fiddler) | Read-only GET/POST queries only; no update calls until EX tests | P1 |
| SEC-04 | Review the code: the only Dataverse writes are in `DataverseRepairGateway` | Confirmed | P1 |
| SEC-05 | Error dialogs and status text after a forced 401/403 | No token, no header values | P1 |

### 6.15 Performance and resilience (PERF / RES)

| ID | Steps | Expected | Pri |
|---|---|---|---|
| PERF-01 | Audit 300 flows | Under 60 s on a normal connection; UI responsive throughout | P1 |
| PERF-02 | Audit 1,000+ flows (FHRC-PERF) | Completes; memory under 1 GB; search under 200 ms | P2 |
| PERF-03 | Export 1,000 findings | Under 10 s | P3 |
| RES-01 | Simulate Power Platform API throttling (429) | Retries honour Retry-After; audit completes or reports health as not checked (Auto) | P2 |
| RES-02 | Disconnect the network during an audit | Clear error; no partial results presented as complete | P2 |
| RES-03 | Dataverse returns an error during execution verification | Item marked Uncertain, never retried (Auto) | P1 |

## 7. Traceability

| Requirement | Automated | Manual |
|---|---|---|
| Every finding has evidence | `AuditEngineTests` | AUD-03 |
| Never changes data during audit or dry run | `Preflight_ready_when_everything_is_verified` (0 writes) | SEC-03, PF-01 |
| No repair without explicit approval | `Nothing_runs_without_approval`, `Items_that_are_not_ready_never_run_even_if_approved` | EX-01, EX-04 |
| Shared-reference impact shown before modification | `Preflight_ready_when_everything_is_verified` (FHRC011) | RP-03, PF-06 |
| Repairs verify the resulting state | `Executes_once_and_verifies`, `Unconfirmed_change_is_uncertain_and_never_retried` | EX-02, EX-03 |
| Unsupported or unsafe changes blocked with an explanation | Preflight tests | PF-02, PF-03, PF-07 |
| No credentials or secret-bearing URLs in reports | `Snapshot_json_never_contains_definitions`, `Forbidden_is_not_retried_and_never_leaks_the_token` | RPT-02, SEC-01, SEC-05 |
| Missing permission never reported as healthy | `Parse_failure_is_not_checked_rather_than_healthy`, `Missing_status_is_not_checked_rather_than_healthy` | AUD-05, PP-04 |
| Dashboard explains auto-off, suspended and failing flows in plain language | `Dlp_suspension_is_critical_and_named`, `Off_flow_with_recent_failures_is_flagged_as_turned_off_after_failures`, `Failing_flow_is_critical_when_most_runs_fail` | DASH-14..16 |
| Dashboard shows current health without sign-in | `Statistics_count_outcomes_rank_failing_flows_and_list_recent_failures` | DASH-01, DASH-02, DASH-08 |
| Bulk on/off by solution respects dependencies | `Children_turn_on_first_and_parents_turn_off_first`, `Bulk_execution_runs_items_in_dependency_order` | BULK-04, BULK-05 |
| Installs and launches in XrmToolBox | — | INS-01..03 |
| 300 flows without freezing the UI | — | PERF-01 |

| Rule | Fixture | Automated test | Manual |
|---|---|---|---|
| FHRC001 | F02 | `Missing_reference_is_critical_and_confirmed` | AUD-01 |
| FHRC002 | F03 | `Unbound_reference_is_high` | AUD-01 |
| FHRC003 | F04 | `Connector_mismatch_is_detected` | AUD-01 |
| FHRC004 | F05 | `Unusable_connection_is_critical_for_every_flow_using_it` | PP-02, PP-03 |
| FHRC005 | F06, F07 | `Off_flow_is_info_and_suspended_flow_is_warning` | AUD-01 |
| FHRC006 | F08 | `Disabled_owner_is_warning` | AUD-01 |
| FHRC007 | TEST-B | `Differences_are_detected_and_ranked` | CMP-01 |
| FHRC008 | F09 | `Unused_reference_is_reported_only_for_full_environment_scope` | AUD-01, AUD-02 |
| FHRC009 | — | `Parse_failure_is_not_checked_rather_than_healthy` | AUD-05 |
| FHRC010 | F13 | `Not_visible_connection_is_reported_once_as_unknown` | PP-02 |
| FHRC011 | F12 | `Preflight_ready_when_everything_is_verified` | PF-06 |
| FHRC013 | F10 | `Each_embedded_connection_gets_its_own_finding` | AUD-01 |
| FHRC014 | F11 | `Inactive_reference_is_high` | AUD-01 |
| FHRC015 | — | `Unrecognised_entry_is_reported_as_unknown` | — |
| FHRC016 | F17 | `On_flow_without_registration_is_critical`, `Missing_registration_is_only_a_warning_when_unlinked_registrations_exist_on_the_table` | TRG-04 |
| FHRC017 | F16 | `Disabled_registration_owner_is_critical_even_when_flow_owner_is_fine` | TRG-03 |
| FHRC018 | F15 | `Unlicensed_administrative_registration_owner_is_high` | TRG-02 |
| FHRC019 | TRG-05 | `Two_registrations_for_one_flow_are_duplicates` | TRG-05 |
| FHRC020 / 021 | F19 / F18 | `User_scope_and_always_false_conditions_are_reported` | TRG-12 |
| FHRC022 | — | `Unlicensed_flow_owner_is_a_warning_but_service_accounts_are_not` | — |
| Silent flows | F15 | `On_flow_without_runs_while_rows_were_created_is_silent`, `Silent_flow_with_trigger_owner_problem_is_one_critical_attention_item` | TRG-09 |

## 8. Entry and exit criteria

**Entry:** CI green on the release commit. Fixture solution present in TEST-A and TEST-B. Accounts from section 3 available.

**Exit:**
- All P1 cases pass.
- At least 90% of P2 cases pass, and every failing P2 has an issue with a workaround in the release notes.
- No open defects of severity S1 or S2.

| Defect severity | Meaning |
|---|---|
| S1 | Unapproved, unverified or wrong-environment change; secret leaked; data loss |
| S2 | Wrong finding (false healthy or missed Critical/High); repair reports a wrong status; crash |
| S3 | Wrong secondary information, layout problem, unclear message |
| S4 | Cosmetic |

## 9. Release acceptance checklist

- [ ] CI build and all automated tests green on the release commit
- [ ] Inventories and audits 300 solution-aware flows without freezing the UI (PERF-01)
- [ ] Every finding has identifiable evidence (AUD-03)
- [ ] Never changes data during audit or preflight (SEC-03, PF-01)
- [ ] No repair can execute without explicit approval (EX-01, EX-04)
- [ ] Shared-reference impact shown before modification (PF-06)
- [ ] Repairs verify the resulting state (EX-02, EX-03)
- [ ] Unsupported changes blocked with an explanation (PF-02, PF-03, PF-07)
- [ ] Reports contain no credentials or secret-bearing URLs (RPT-02, SEC-01)
- [ ] Installs and launches through XrmToolBox (INS-01..03)
- [ ] README permission matrix and known limitations up to date

## 10. Risks and known limitations to verify

| Risk | Mitigation or test |
|---|---|
| Power Apps / Power Automate management API endpoints are not formally versioned for third-party use and may change | Health failures degrade to "Not checked" (PP-04); re-run PP and RUN cases on every release |
| The default public client id may be blocked by tenant policy | Settings allow your own app registration (PP-09) |
| Connection-reference changes propagate to flows asynchronously | Executor verifies the reference row; EX-02 confirms the flow actually runs |
| Canvas apps using a reference aren't analysed | Stated in the rebind dialog and preflight |
| Some fixture states can't be created through supported UI | Covered by automated tests; recorded in the test report |
