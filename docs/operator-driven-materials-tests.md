# Operator-driven materials — phase 1 acceptance checks

Run on a disposable SQL Server database with the new migration. Do not deploy this phase as a complete contract-processing workflow.

- Existing issued requests retain recorded owner (legacy defaults to company); pending requests require explicit warehouse selection regardless of stored boolean.
- Operator submits material, quantity and notes without BOM or ownership selection. Verify both operator forms and server-side creation.
- Warehouse queue groups requests by production order, showing order number and customer. Both company and that customer's available quantities appear. View-only users cannot choose or issue stock.
- A has 10,500 sheets, B has 5,000 identical sheets, company has 1,000. Request 10,400 for A. Warehouse selects A; issue moves only A's stock, preserving lot and owner. Company selection must not substitute customer stock.
- Reject incomplete or stale allocation payloads. For multi-line requests select source independently on every line. Combined lines for the same item and owner cannot exceed that owner's stock. Changing source clears issue confirmation.
- Issue 6 kg company ink; no new consumption record at issue. Settle 4.8 kg used and 1.2 returned. Verify stock, posted consumption, counters and settled history.
- Settle A's paper: 10,300 used and 100 returned. A has 200 sheets left; B and company balances unchanged. Consumption retains A's ownership.
- Reject insufficient stock, invalid owner, >3 decimal places, duplicate issue and oversettlement. Verify atomic rollback and concurrency. Issued history records warehouse choice; issue document identifies issuing employee.
- Legacy ProductionMaterialConsumption rows linked to ProductionIssue represent issued quantities, not confirmed consumption. Job-cost consumers must filter to posted ProductionConsumption documents (or read issue ActualConsumedQuantity).
- Finished goods conversion, QC, job-level WIP isolation, quotation/invoice service lines and customer-owned dispatch are not implemented. Do not use company-owned QC or delivery as a workaround.
