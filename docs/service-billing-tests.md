# Service billing — first commercial increment

Manual acceptance cases (not yet executed). Apply migrations to a disposable SQL Server database.

- Verify the service catalog is independent of Items and cannot be allocated as stock. Six internal codes are seeded without tax codes or tariffs. An authorized quotation editor can create a reusable service; duplicate codes are rejected.
- Create a new job with a physical output item, quantity 10,000, no BOM. Create quote, select PRINT or BUNDLE, enter agreed description, per-output-unit price and verified tax metadata. Customer paper/ink are not commercial lines; record material terms in notes. A new quote cannot be sent without an active selected service and description.
- Changing selected service clears old price and tax fields. Preview displays service description first, physical job as reference. Proof acceptance and quotation totals continue to work.
- Accept quote, verify order copies service ID/description and still uses physical ItemId for planning. Existing accepted legacy quotes/order lines/invoices retain their original labels and quantities.
- On a shipment supported by current shipment readiness, invoice copies service description and ID from accepted order/quote; TaxItemName and tax report payload use service description, not finished item name. A mismatch blocks invoice creation. Verify partial-invoice rounding with existing InvoiceVat allocation.
- Changing the catalog later must not alter accepted descriptions or issued invoice names. Permissions must block unauthorized catalog creation.
- This phase keeps one bundled billable service per physical output unit, one quote line per job, and existing shipment-linked invoicing. Separate billing units, independent multi-service lines, fixed setup charges, tariffs and catalog edit/deactivate UI are not implemented. Customer-owned lot dispatch and customer invoice readiness remain pending; do not attempt to ship through the legacy company-stock path.
