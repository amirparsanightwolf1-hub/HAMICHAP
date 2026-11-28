# Customer processing output — phase 2 acceptance scenarios

Run against a disposable migrated SQL Server database; these are manual test cases, not executed test results.

1. Create two active jobs for the same customer using the same paper and lot. Warehouse selects the customer source on both. Verify each issue uses PROD-JOB-{orderId}; settle job A without decreasing B's floor stock. Generic posting with another order ID must reject job-location movements.
2. Job A: receive 10,500 sheets; issue 10,400; settle 10,300 used and 100 returned. Settle all company consumables, complete every operation. Verify 200 unused customer sheets and no job-floor balance.
3. Final QC: one planned output item, 10,000 accepted, 300 rejected, zero rework. Select the job production location, finished warehouse and waste location. Verify accepted and rejected batches are distinct, customer-owned, linked to QC and order; no company finished balance created, no second decrease of raw paper, and produced quantity equals accepted quantity. Customer inventory shows finished, waste and unused material separately.
4. Post the same QC twice, including concurrent posting. Exactly one batch per result; reject another inspection creating output for the same job. Verify rollback if a posting fails.
5. Reject unsettled issues, pending requests, incomplete operations, wrong item/location/owner, excessive accepted quantity, legacy shared-floor issues, existing output records, and nonzero rework. Existing untracked finished item with stock or history must not be silently converted to lot tracking.
6. Verify existing company-only QC behavior remains unchanged. New output posting is restricted to the authorized QC service, not a manual receipt or stock adjustment.

Limits: one finished output item and one final QC batch per customer-processing job; no rework/reinspection or supplemental shortfall production yet. Physical output is measured by QC and not calculated from raw paper units. Existing legacy job-floor balances are not migrated. Customer-owned output is not dispatchable through current company-owned sales delivery; the service billing and dispatch changes must follow before deployment.
