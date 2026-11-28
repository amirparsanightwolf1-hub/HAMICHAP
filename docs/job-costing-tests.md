# Direct order costing — manual acceptance cases

Not executed. Apply all migrations on a disposable SQL Server database.

- Administrator grants Finance.JobCosts.View and optionally Finance.JobCosts.Record. A warehouse/operator account without view permission cannot read cost records even by direct URL; view-only cannot save.
- Create a customer-processing order, issue 6 kg ink and settle 4.8 used / 1.2 returned. Only the posted 4.8 consumption line is an eligible monetary cost source. Customer paper is shown separately in quantity only. Legacy issue-linked ProductionMaterialConsumption rows are ignored.
- Enter a documented 4.8 kg unit cost in the agreed quotation currency. Quantity cannot be changed. Missing prices remain unknown, never zero; explicit zero requires a reference. New revision retains previous values, employee and UTC time. Reject stale expected revision, negative values, mismatched order/source, invalid currency and amount overflow.
- Completed operation with Started 08:00, Paused 09:00, Resumed 09:30, Finished 10:00 yields 1.5 machine hours; invalid or missing intervals require documented manual hours. Labor uses documented person-hours; outsourcing uses one actual charge. No assumed wages, purchase costs or tariffs.
- Aggregate net issued invoices and net paid invoices separately; do not include VAT or payment as consumption. Compare total direct costs to net invoiced amount only once source rows are complete, production/settlement/QC/delivery and billing checks pass. Display no contribution with missing, stale, inconsistent or cancelled sources.
- Multi-job quotations share one sales order, so this is order-level contribution, not per individual job allocation. Manual rates are documented costing inputs, not automatic inventory valuation, accounting postings or a general ledger. No exchange conversion, overhead allocation, actual payroll integration or supplier purchasing integration. Full net profit is not calculated.
