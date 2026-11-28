# Operator-driven materials — phase 1 acceptance checks

Run on a disposable SQL Server database with the new migration. Do not deploy this phase as a complete contract-processing workflow.

- Existing requests default to company stock; existing BOM/reservation paths remain available. A scheduled operator can submit a request without a BOM.
- Customer A has 10,500 sheets, B has 5,000 identical sheets, company has 1,000. Request 10,400 for A with customer-owned selected. Available must be 10,500. Issue moves only A's stock, preserving lot and owner. Company request must never substitute customer stock.
- Issue 6 kg company ink; no new consumption record at issue. Settle 4.8 kg used and 1.2 returned. Verify stock, posted consumption document, issue counters, actual consumption row and settled history.
- Settle A's paper: 10,300 used and 100 returned. A has 200 sheets left; B and company balances unchanged. Consumption document retains A's ownership.
- Reject insufficient stock, invalid owner, >3 decimal places, duplicate issue and oversettlement. Verify atomic rollback and concurrent issue/settlement.
- Legacy ProductionMaterialConsumption rows linked to ProductionIssue represent issued quantities, not confirmed consumption. Job-cost consumers must filter to posted ProductionConsumption documents (or read issue ActualConsumedQuantity). Historical rows are intentionally preserved.
- Finished goods conversion, QC, job-level WIP isolation, quotation/invoice service lines and customer-owned dispatch are not implemented in this phase. Do not use company-owned QC or delivery as a workaround.
