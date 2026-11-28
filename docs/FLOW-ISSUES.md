# Common Power Automate cloud flow problems and how FHRC finds them

This guide lists the problems that most often stop cloud flows in Dataverse / Dynamics 365 environments. For each one it says what the user sees, why it happens, how Flow Health & Repair Center (FHRC) detects it, and how to fix it. The **Needs attention** list on the dashboard uses the same wording.

Sources: Microsoft Learn: *Cloud flow error code reference*, *Fix connection failures in cloud flows*, *Troubleshoot a cloud flow*, *Troubleshoot trigger problems*, *Understand platform limits*, *DLP impact on apps and flows*, *Manage orphaned flows*, *Cloud flow run history in Dataverse*, and the `workflow` and `flowrun` table references.

## 1. Flows that stop by themselves

These are the ones that surprise people most: nobody turned the flow off, yet it no longer runs.

| # | Problem | Why it happens | How FHRC detects it | What to do |
|---|---|---|---|---|
| 1.1 | **Suspended by a data policy (DLP)** | An admin data policy blocks a connector, or a combination of connectors, that the flow uses. A background job suspends the flow, so a flow that worked yesterday can be suspended today after a policy change. | `workflow.statecode = 2` (Suspended) with `statuscode = 3` (CompanyDLPViolation); the reason text from `suspensionreasondetails` when Power Automate recorded one. Dashboard: **Critical, "Suspended by a data policy (DLP)"**. | Check the data policies in the Power Platform admin center or remove the blocked connector, then turn the flow on. |
| 1.2 | **Suspended by Power Automate** | Repeated failures, continuous throttling, or a licence or capability problem (for example a desktop-flow capability). | `statecode = 2` with another status; `suspensionreasondetails` when present. **Critical**. | Fix the cause shown in the flow's details or last failed run, then turn the flow on. |
| 1.3 | **Turned off after failing for 14 days** | A cloud flow whose trigger or actions fail continuously is turned off after 14 days. | Flow is **Off** but had failed runs in the dashboard period (FlowRun table): **High, "Turned off after failures"**, with the last error explained. | Fix the error (often a connection), then turn the flow on. |
| 1.4 | **Turned off after 14 days of throttling** | Flows that hit request limits continuously for 14 days are turned off. | Last errors classified as **Throttled** (429, "quota", "rate limit"); the flow is listed as failing, or as turned off after failures. | Add delays and retry policies, reduce loops and polling, or move to a higher licence. |
| 1.5 | **Turned off after 90 days without a run** | On Free, Trial, Community and Microsoft 365 plans, a flow with no successful trigger for 90 days gets a warning email and is turned off 30 days later. | Not detectable from Dataverse alone (the owner's licence isn't stored). FlowRun shows flows with no runs; review rarely used flows. | Give the owner a standalone Power Automate licence, or run the flow periodically. |
| 1.6 | **Environment in admin mode** | Admin mode with background operations turned off stops all flows. | Not detected (environment setting). | Turn off admin mode or allow background operations. |

## 2. Connections and sign-in (the most common reason a working flow breaks)

| # | Problem | Typical error | How FHRC detects it | What to do |
|---|---|---|---|---|
| 2.1 | **Connection broken, expired or deleted** | `InvalidConnection`, `ConnectionAuthorizationFailed` | Run errors classified as **Connection problem**. Audit (signed in): **FHRC004** (connection in error or deleted). | Fix or re-authenticate the connection, or point the reference to a working connection (Repair → rebind). |
| 2.2 | **Sign-in expired** | `Unauthorized` / 401, "token is expired", AADSTS… | Run errors classified as **Sign-in expired**. OAuth refresh tokens expire after about 90 days of inactivity, so rarely used flows are most at risk. | Re-authenticate the connection; renew the app registration secret or certificate. |
| 2.3 | **Connection reference missing or not bound** | Flow can't start or turn on after a solution import | Audit **FHRC001** (missing reference), **FHRC002** (no connection), **FHRC014** (inactive reference). Dashboard: **Connection problem** (Critical if the flow is on, High if off). | Import the reference or bind a connection (deployment settings or Repair → rebind). |
| 2.4 | **Wrong connector on the reference** | Flow fails after deployment | Audit **FHRC003**. | Point the flow to a reference for the right connector. |
| 2.5 | **Embedded connection instead of a reference** | Works in DEV, breaks after moving to UAT/PROD | Audit **FHRC013**. | Edit the flow in a solution and switch the connector to a connection reference. |
| 2.6 | **No permission** | `Forbidden` / 403 | Run errors classified as **No permission**. | Give the connection's account the needed role or sharing, or use another connection. DLP can also cause 403. |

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

## What the dashboard needs to show all of this

| Data | Source | Needs |
|---|---|---|
| On / off / suspended, DLP status, suspension reason, owner | Dataverse `workflow`, `systemuser` | Read access (no sign-in) |
| Run results and errors | Dataverse `flowrun` (solution flows, 28 days by default) | Run history in Dataverse turned on; otherwise sign in to use the Power Automate API sample |
| Connection references, child flows, embedded connections | Audit of flow definitions | Run audit |
| Whether each connection still works | Power Apps connections API | Run audit while signed in to Power Platform |

## Known limits

- Run history in Dataverse only covers solution flows, can have gaps (Microsoft documents it as not fully lossless), and can be turned off for an environment.
- "Turned off after failures" is an inference: Dataverse doesn't record *who* turned a flow off. The dashboard says "Power Automate … or someone may also have turned it off".
- The 90-day inactivity rule depends on the owner's licence, which Dataverse doesn't expose.
