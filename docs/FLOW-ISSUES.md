# Common Power Automate cloud flow problems and how FHRC finds them

This guide lists the problems that most often stop cloud flows in Dataverse / Dynamics 365 environments. For each one it says what the user sees, why it happens, how Flow Health & Repair Center (FHRC) detects it, and how to fix it. The **Needs attention** list on the dashboard uses the same wording.

Sources: Microsoft Learn: *Cloud flow error code reference*, *Fix connection failures in cloud flows*, *Troubleshoot a cloud flow*, *Troubleshoot trigger problems*, *Understand platform limits*, *DLP impact on apps and flows*, *Manage orphaned flows*, *Cloud flow run history in Dataverse*, and the `workflow` and `flowrun` table references. Section 6 (hidden problems) has its own source list.

Rows marked **Planned** are not detected yet; they describe the check FHRC should add.

## 1. Flows that stop by themselves

These are the ones that surprise people most: nobody turned the flow off, yet it no longer runs.

| # | Problem | Why it happens | How FHRC detects it | What to do |
|---|---|---|---|---|
| 1.1 | **Suspended by a data policy (DLP)** | An admin data policy blocks a connector, or a combination of connectors, that the flow uses. A background job suspends the flow, so a flow that worked yesterday can be suspended today after a policy change. | `workflow.statecode = 2` (Suspended) with `statuscode = 3` (CompanyDLPViolation); the reason text from `suspensionreasondetails` when Power Automate recorded one. Dashboard: **Critical, "Suspended by a data policy (DLP)"**. | Check the data policies in the Power Platform admin center or remove the blocked connector, then turn the flow on. |
| 1.2 | **Suspended by Power Automate** | Repeated failures, continuous throttling, or a licence or capability problem (for example a desktop-flow capability). | `statecode = 2` with another status; `suspensionreasondetails` when present. **Critical**. | Fix the cause shown in the flow's details or last failed run, then turn the flow on. |
| 1.3 | **Turned off after failing for 14 days** | A cloud flow whose trigger or actions fail continuously is turned off after 14 days. | Flow is **Off** but had failed runs in the dashboard period (FlowRun table): **High, "Turned off after failures"**, with the last error explained. | Fix the error (often a connection), then turn the flow on. |
| 1.4 | **Turned off after 14 days of throttling** | Flows that hit request limits continuously for 14 days are turned off. | Last errors classified as **Throttled** (429, "quota", "rate limit"); the flow is listed as failing, or as turned off after failures. | Add delays and retry policies, reduce loops and polling, or move to a higher licence. |
| 1.5 | **Turned off after 90 days without a run** | A flow that isn't triggered for 90 days might be turned off. Owners with a Premium licence and flows with a Process (per-flow) licence are exempt. Owners and co-owners get an email 30 days before. Annual or rarely used processes are the typical victims. | Not detectable from Dataverse alone (the owner's licence isn't stored). FlowRun shows flows with no runs; review rarely used flows. **Planned:** list "On, no run in 60+ days" flows as *At risk of 90-day turn-off*. | Give the owner a Premium licence or the flow a Process licence, or make sure it runs. |
| 1.6 | **Environment in admin mode / background operations off** | With background operations disabled, Dataverse-triggered flows ("When a row is added, modified or deleted") **don't fire**, while scheduled (recurrence) flows keep running, so the environment looks half-alive. | Not detected (environment setting). **Planned:** read the environment's admin mode / background operations state when signed in. | Turn off admin mode or allow background operations. |
| 1.7 | **Premium flow whose owner lost the Premium licence** | Licence expired, trial ended, or owner left. The flow is downgraded to lower performance, owners are notified, and it's turned off after 14 days if nothing is done. | Run errors classified as **Licence problem** once it starts failing. **FHRC022, Warning (unverified)** "Flow owner has no licence": owner `systemuser.islicensed = false` on an On flow (application and non-interactive users excluded). | Assign Power Automate Premium to the owner, or a Process licence to the flow. |
| 1.8 | **Premium flow owned by a service principal without a licence** | A flow owned by an application user (service principal) that uses premium features can be suspended as "not compliant" unless a licensed user is designated for it or it has a Process licence. | `statecode = 2` (Suspended) with the reason text. **Planned:** flag On flows owned by application users that use premium connectors. | Designate a licensed user for the flow or assign a Process licence. |
| 1.9 | **Tenant licence enforcement** | When an admin is notified about unlicensed premium flows and does nothing, environment operations (create, copy, restore) are blocked after 90 days and flows can be suspended after 180 days. | Suspended flows appear as 1.2. The Power Platform PowerShell cmdlet `Get-AdminFlowAtRiskOfSuspension` lists flows at risk before it happens. | Review licence reports; license owners or flows. |
| 1.10 | **Turned off by an environment copy** | After *Copy environment*, the target is in admin mode with background operations off, and solution flows are copied **turned off**. Turning admin mode off doesn't turn them back on. | Dashboard shows all flows Off. | Turn the flows on (Bulk on/off per solution). |
| 1.11 | **Left off by a solution import** | Import tries to restore the state the flow had at export. A flow that was off at export, that is off in the target, or whose connection references get no connection stays **off** after import. | Flows **Off** after a deployment; audit FHRC001/002/014 for unbound references. | Bind connections and turn the flows on after every deployment (Bulk on/off per solution). |

## 2. Connections and sign-in (the most common reason a working flow breaks)

| # | Problem | Typical error | How FHRC detects it | What to do |
|---|---|---|---|---|
| 2.1 | **Connection broken, expired or deleted** | `InvalidConnection`, `ConnectionAuthorizationFailed` | Run errors classified as **Connection problem**. Audit (signed in): **FHRC004** (connection in error or deleted). | Fix or re-authenticate the connection, or point the reference to a working connection (Repair → rebind). |
| 2.2 | **Sign-in expired** | `Unauthorized` / 401, "token is expired", AADSTS… | Run errors classified as **Sign-in expired**. OAuth refresh tokens expire after about 90 days of inactivity, so rarely used flows are most at risk. | Re-authenticate the connection; renew the app registration secret or certificate. |
| 2.3 | **Connection reference missing or not bound** | Flow can't start or turn on after a solution import | Audit **FHRC001** (missing reference), **FHRC002** (no connection), **FHRC014** (inactive reference). Dashboard: **Connection problem** (Critical if the flow is on, High if off). | Import the reference or bind a connection (deployment settings or Repair → rebind). |
| 2.4 | **Wrong connector on the reference** | Flow fails after deployment | Audit **FHRC003**. | Point the flow to a reference for the right connector. |
| 2.5 | **Embedded connection instead of a reference** | Works in DEV, breaks after moving to UAT/PROD | Audit **FHRC013**. | Edit the flow in a solution and switch the connector to a connection reference. |
| 2.6 | **No permission** | `Forbidden` / 403 | Run errors classified as **No permission**. | Give the connection's account the needed role or sharing, or use another connection. DLP can also cause 403. |
| 2.7 | **Conditional Access, MFA or Terms of Use** | "Failed to refresh access token", AADSTS policy errors | A Conditional Access or Terms of Use policy added after connections were created makes future runs fail, because connections refresh their tokens in the background without a user present. Run errors classified as **Sign-in expired** / **Connection problem**. | Exclude service accounts used by flow connections from Terms of Use policies; align Conditional Access with Microsoft's Power Automate guidance; re-authenticate. |

## 3. Ownership and licences

| # | Problem | Why it happens | How FHRC detects it | What to do |
|---|---|---|---|---|
| 3.1 | **Owner left the company** | Flows owned by a disabled user can stop when their licence or connections are removed; orphaned flows without co-owners are hard to manage. | Owner's `systemuser.isdisabled`: audit **FHRC006**, dashboard **Warning "Owner account is disabled"** for flows that are on. | Change the owner to a service account or application user and check its connections. |
| 3.2 | **Premium connector without a premium licence** | `DirectApiAuthorizationRequired` | Run errors classified as **Licence problem**. | Assign a Power Automate Premium (or per-flow/process) licence. |

## 4. Errors inside runs

| # | Problem | Typical error | Plain explanation shown | What to do |
|---|---|---|---|---|
| 4.1 | **A step failed** | `ActionFailed`, "No dependent actions succeeded" | Summary only; the real reason is on the red step. FHRC unwraps nested JSON errors to show the innermost message. | Open the run (double-click in the dashboard) and read the failed step. |
| 4.2 | **Expression error** | `ExpressionEvaluationFailed`, `InvalidTemplate`, `ContentConversionFailed` | A formula got an unexpected (often empty) value. | Add null checks (`coalesce`, `empty`) or conversions. |
| 4.3 | **Item not found** | `NotFound` / 404 | Record, file or list deleted or renamed. | Check the item exists; avoid hard-coded ids. |
| 4.4 | **Invalid data sent** | `BadRequest` / 400 | The target system rejected the data. | Compare the step's inputs with what the system expects. |
| 4.5 | **Timed out** | `ActionTimedOut`, `OperationTimedOut` | An action or wait took too long. | Raise the timeout, process less per run, handle the timeout branch. |
| 4.6 | **Loop limit reached** | `WorkflowRunActionRepetitionQuotaExceeded` | Too many items in an Apply to each. | Filter at the source, or use Select/Filter array. |
| 4.7 | **Throttled** | 429, `FlowRunQuotaExceeded` | Request limits reached; 14 days of this turns the flow off. | Delays, retry policy, fewer calls, higher licence. |
| 4.8 | **Service temporarily unavailable** | 502 / 503 | Usually temporary (service or on-premises gateway). | Turn on retry; check the gateway if it repeats. |
| 4.9 | **Stopped by the flow itself** | Terminate (Failed) | A business rule ended the run as failed. | Check the condition before Terminate; may be expected. |

## 5. Dependencies between flows

| # | Problem | How FHRC detects it | What to do |
|---|---|---|---|
| 5.1 | **Parent flow can't turn on because a child flow is off** | Child flows are read from each definition ("Run a Child Flow"). Bulk on/off turns children on first; preflight warns when a child would stay off. | Turn the child flows on first (bulk on/off does this automatically). |
| 5.2 | **Turning off a child breaks the flows that call it** | Preflight warns and names the active callers. | Turn the callers off first, or keep the child on. |

## 6. Hidden problems: the flow is On, everything looks fine, but nothing runs

These are the hardest cases: the flow is **On**, its connections work, the audit has no findings, and there is no failed run to look at, because the flow never starts. They mostly concern Dataverse triggers ("When a row is added, modified or deleted"). Behind every such trigger Dataverse keeps a hidden **trigger registration** (`callbackregistration` row). It is created when the flow is turned on and is **owned by the user who turned it on**, which can be a different person from the flow owner and the connection owner.

| # | Problem | Why it happens | How to check by hand | How FHRC detects it (1.2026.11.15) |
|---|---|---|---|---|
| 6.1 | **Trigger registration owned by a disabled user** | The person who last turned the flow on was disabled (left, offboarded). Dataverse can't deliver events through a registration whose owner is disabled; the failed background job says *"The specified user … is disabled"*. Changing the flow owner doesn't help, because the registration keeps its own owner. | `callbackregistrations` for the table → `_ownerid_value` → `systemusers(id)?$select=fullname,isdisabled`. Failed System Jobs mentioning *CallbackRegistration*. | **FHRC017, Critical** "Trigger owned by a disabled user"; Triggers tab. |
| 6.2 | **Trigger registration owned by an unlicensed / Administrative-access user** *(confirmed in a real case, not documented by Microsoft)* | Registration owner not disabled, but unlicensed and in **Administrative** access mode. All flows registered by that user had no runs while others ran normally, and Dataverse logged **no error** (no failed System Job), so nothing points at the cause. Turning the flow off/on alone isn't enough here: because the owner is still *enabled*, the old registration stays. Deleting the registration and then turning the flow off/on as an active licensed user made the flow trigger again. | Same queries; check `isdisabled`, `islicensed` and `accessmode` (1 = Administrative). | **FHRC018, High** "Trigger owned by an unlicensed or administrative account", with owner, state and registration date; **Critical** on the dashboard when combined with 6.11. |
| 6.3 | **Trigger registration missing** | Registration deleted, never created after a solution import, or lost. Without it the flow can't trigger. | `callbackregistrations?$filter=entityname eq '<table>' and softdeletestatus eq 0` returns nothing for the flow. | **FHRC016, Critical** "Trigger is not registered"; **Warning (unverified)** when older-format registrations on the same table might belong to the flow. |
| 6.4 | **Trigger couldn't be registered** | Power Automate retried registering the trigger and gave up ("There's a problem with the flow's trigger" in the flow details). It won't trigger until fixed. | Flow details page in Power Automate. | Not detected yet (planned: read the trigger status from the Power Automate API when signed in). Shows up as a silent flow (6.11). |
| 6.5 | **Duplicate trigger registrations** | Repeated off/on or registration errors leave two active registrations → the flow runs **twice** per change (duplicate records, double emails). | More than one active registration for the same flow / table / message / filter. | **FHRC019, Warning** "Duplicate trigger registrations". |
| 6.6 | **Trigger condition is false** | A trigger condition (trigger *Settings*) that evaluates to false means no run is created and **nothing appears in run history**; *All runs* can show the trigger check as *skipped*. A typo can make it permanently false. | Trigger *Settings* → *Trigger conditions*; *All runs* for skipped checks. | **FHRC021, High** for constant-false conditions (`@false`, `@equals(1,2)`); all conditions are shown in flow details and the Triggers tab. |
| 6.7 | **Row filter or column filter never matches** | *Filter rows* (OData) or *Select columns*: an update that changes none of the selected columns doesn't trigger; a row that fails the filter is skipped (failed validation can show in System Jobs). | Registration `filterexpression` / `filteringattributes`; compare with the data actually written. | Filter shown in flow details and the Triggers tab; a silent flow with a filter is reported as **Warning** (rows counted without the filter). |
| 6.8 | **Scope = User** | The trigger only fires for rows **owned by the registration owner**. Rows created by other users or integrations never start the flow. | Registration `scope` (1 = User, 2 = Business unit, 3 = Parent/child BU, 4 = Organization). | **FHRC020, Info** "Trigger only fires for one user's rows". |
| 6.9 | **Integrations bypass flows on purpose** | Code, plug-ins or data-load tools can send `SuppressCallbackRegistrationExpanderJob`, which skips **all** flows for that operation. No special privilege is needed, so a migration or integration can silently skip business flows. | Ask integration owners; compare record counts with run counts. | Shows up as a silent flow (6.11). |
| 6.10 | **Events delayed, not lost** | Triggers run through Dataverse's asynchronous service; a backlog (thousands of jobs *Waiting*) delays flows by minutes or hours. | System Jobs waiting count. | **Planned:** show the async backlog on the dashboard. |
| 6.11 | **"Silent flow": On, no runs, but the table is busy** | Any of 6.1–6.10. This is the symptom that catches them all. | Compare new/changed rows in the trigger table with the flow's runs for the same period. | **Dashboard, High** "On, but not triggering: no runs since … while N new rows appeared in table …"; **Critical** "Not triggering: <cause>" when an audit rule (FHRC016/017/018/021) explains it. Needs an audit of the same scope and run history from the Dataverse FlowRun table; only solution flows. |

**Fix for 6.1–6.5:**
1. Turn the flow **off**.
2. If the registration's owner is still *enabled* (case 6.2) or there are duplicates (6.5), **delete** the flow's `callbackregistration` row(s). When the owner is disabled (6.1), turning the flow off and on usually removes it by itself.
3. Turn the flow **on** as an active, licensed account, ideally a service account that won't be disabled. A new registration owned by that account is created.
4. Check there is exactly **one** active registration with the right owner, then create or change a test row.

When someone leaves, or loses their licence, search `callbackregistrations` for rows they own.

Run history is kept 28 days by default, so "no runs" over a longer period can't be seen in the flow's history; the silent-flow check must use the period that run history covers.

### Sources for sections 1.5–1.11, 2.7 and 6

- Microsoft Learn: *Troubleshoot known issues with Dataverse* (flow not triggering, callback registrations, duplicates, delays); *Limits of automated, scheduled, and instant flows* (14-day and 90-day rules); *Power Automate licensing FAQ*; *When premium flows are subject to licence enforcement*; *Assign a user licence to a flow owned by a service principal*; *Administration mode*; *Copy an environment*; *Import a solution* (flow state after import); *Bypass Power Automate flows* (`SuppressCallbackRegistrationExpanderJob`); *Troubleshoot trigger problems* (skipped trigger checks, trigger registration failures); *Get started with triggers* (trigger conditions); *Recommendations for Conditional Access and MFA in Power Automate*; *Troubleshoot broken connections*; *Missing runs or triggers history*.
- Community: Nishant Rana, *Fixed – Flow not getting triggered (Callback Registration)* (disabled registration owner, off/on behaviour); Robert Wray, *What can cause the trigger for a Power Automate flow to stop firing?*; Power Platform Community thread *Dataverse flow triggering twice* (duplicate registrations confirmed with Microsoft Support).

## What the dashboard needs to show all of this

| Data | Source | Needs |
|---|---|---|
| On / off / suspended, DLP status, suspension reason, owner | Dataverse `workflow`, `systemuser` | Read access (no sign-in) |
| Run results and errors | Dataverse `flowrun` (solution flows, 28 days by default) | Run history in Dataverse turned on; otherwise sign in to use the Power Automate API sample |
| Connection references, child flows, embedded connections | Audit of flow definitions | Run audit |
| Whether each connection still works | Power Apps connections API | Run audit while signed in to Power Platform |
| Trigger registrations, their owner, scope and filters (section 6) | Dataverse `callbackregistration`, `systemuser` | Read access to `callbackregistration` (usually System Administrator); otherwise the audit says "not checked" |
| Table activity for the silent-flow check | Aggregate count of rows created/modified in the trigger table (up to 50,000) | Read access to that table; audit of the same scope; FlowRun run history |
| Failed or waiting trigger jobs (planned) | Dataverse `asyncoperation` (System Jobs) | Read access |

## Known limits

- Run history in Dataverse only covers solution flows, can have gaps (Microsoft documents it as not fully lossless), and can be turned off for an environment.
- "Turned off after failures" is an inference: Dataverse doesn't record *who* turned a flow off. The dashboard says "Power Automate … or someone may also have turned it off".
- The 90-day inactivity rule depends on the owner's licence, which Dataverse doesn't expose.
- The `callbackregistration` name format isn't documented. Newer Dataverse triggers use the flow's ID as the first part of the name; legacy ones don't. Planned checks must match on it and show unmatched registrations separately instead of guessing.
