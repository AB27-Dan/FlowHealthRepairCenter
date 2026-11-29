# Flow Health & Repair Center

XrmToolBox tool for **Power Automate cloud flows** in Dataverse / Dynamics 365, by **Abhishek Bhansali**, [365solution](https://www.365solution.dk/).

## What it does

- **Health dashboard**: run success rate, failed runs, flows that need attention, top failing flows and recent failures, explained in plain language.
- **Flows turned off automatically**: finds flows suspended by DLP policies or by the platform, and flows turned off after repeated failures.
- **Bulk on/off per solution**: tick the flows in a solution and turn them on or off together. Child flows are handled in the right order.
- **Audit**: checks flows and connection references for missing or broken connections, disabled flow owners and other common problems.
- **Connection health and run history**: after you sign in to Power Platform.
- **Safe repair**: fixes connection references or flow states with preflight checks, explicit approval, verification and a rollback plan.
- **Compare environments** and export **CSV / JSON reports**.

The tool is **read-only** until you turn on repair mode.

## Install

1. Open XrmToolBox and go to **Tool Library**.
2. Search for **Flow Health** and click **Install**.
3. Connect to an environment and open **Flow Health & Repair Center**.

## Requirements

- XrmToolBox 1.2025.10.74 or newer.
- A Dataverse / Dynamics 365 environment with solution-aware Power Automate cloud flows.
- Signing in to Power Platform is optional. It adds connection health and run history from the Power Automate API.

## Publisher

Developed by Abhishek Bhansali at [365solution](https://www.365solution.dk/).
