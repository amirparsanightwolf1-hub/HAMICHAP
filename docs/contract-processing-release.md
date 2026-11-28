# Contract processing release gate

The pull-request build compiles the web application and runs the dependency-free ContractProcessing.Checks console project. Checks cover allocation choices, grouped demand, service snapshots, invoice rounding, machine event durations, missing and stale cost records, and migration SQL generation. They do not execute SQL or test Blazor browser interaction.

Warehouse notifications and employee inbox now route users to the order allocation queue rather than issuing stock without the manager's explicit owner choice.

Before deployment, run the five manual acceptance documents on a disposable SQL Server restored from a representative backup. Reconcile historical issue-linked consumption, shared floor stock and incorrect returns. Take a backup and validate upgrade and rollback strategy. Do not treat the build or console checks as end-to-end validation. The supported workflow remains single owner per request line, single final QC batch/output, bundled per-output service price, invoice-linked dispatch holds, and documented direct order costs. Independent service quantities, rework and automatic valuation are outside this increment.
