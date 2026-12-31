# CEO Calendar → automatic machine-operation schedule

## What each role controls

**CEO — `/production/planning`**: The original Sales-first Jalali Month/Week/Day calendar and shift coloring. The CEO determines the production order's earliest start, final deadline, allowable shifts and overall estimated productive duration. The Production Manager cannot change these order-level CEO fields here.

**Production Manager — `/production/machine-schedule`**: The same calendar shows approved order windows and operation bookings with stage number, assigned machine, operation description and duration. The manager can automatically schedule an approved route or place a confirmed order at a specific start time within its approved window. A machine workload grid visualizes bookings per machine and highlights historical conflicts. Floor Manager can view the plan.

## Sales-derived stages

On opening Machine Schedule, orders with no route imported yet are read from their source `SalesOrder → Quotation → SalesRequest` and the `JobSpecificationJson` saved by `SheetJobEdit.razor` or `RollJobEdit.razor`. The `ProductionJobRouting` service generates initial operation stages:

- **Other sheet materials**: Polar cutting when cutting dimensions are specified; Heidelberg offset printing as the default print stage; Wenchun lamination; Tops 102 / Heidelberg spot UV; Heidelberg varnish/cylinder coating; Sakurai screen printing where specified; SBL die-cutting; Folder-gluer for box assembly.
- **Roll**: Nilpeter 1 or 2 offset/flexo printing; Wenchun film/lamination; Folder-gluer when machine gluing is requested. Roll die-cutting, foil stamping and other finishing operations without a verified machine capability are flagged **REVIEW** for explicit manager machine selection.

Each initial stage gets an estimated share of the CEO's production duration, giving the manager editable starting values. Initial suggestions are created **only once** per production order, protected by `OperationsRouteInitialized`: later changes from the manager to machine assignments, stage names, durations and order sequence are preserved, and removed stages do not reappear on refresh. A **Restore suggested stages from Sales** button is available only if the order has no stages. A manual **Add operation** section remains collapsed unless needed.

For multi-machine capabilities (e.g. Nilpeter 1 or 2, Tops 102 or Heidelberg for spot UV), the scheduler chooses the **earliest-available compatible machine**. An automatic booking records the chosen machine on the schedule. Replanning checks availability again, including after a duration edit. A machine explicitly saved in the operation editor takes precedence. Jobs saved by older versions can have a fixed work center even if the original assignment was automatic. To let the planner choose again, select the automatic option in the operation editor and save. Unmapped stages cannot be scheduled until the manager chooses an active machine.

## Paper sheet printing

The paper sheet editor accepts a print run estimate in minutes. It includes inline varnish. If the estimate is blank, the planner uses the press share of the available variable time. New orders keep the existing estimates for cutting and other operations. Previously imported routes stay intact.

The sheet editor keeps the inspector and sample choices together and adds a design checkbox for paper. The existing plate provider and count determine whether the job requires plate making. The production schedule shows the time breakdown.

Before the press run, the scheduler books the following work in order when applicable.

| Resource | When booked | Productive minutes |
| --- | --- | ---: |
| Design team | Design required | 60 |
| Lithography | New in-house plates | 10 per plate |

Sales selects a plate provider before saving a paper job with a positive plate count. The entered plate count takes precedence over the calculated count. Archived and customer-supplied plates take zero lithography minutes. Design and plate making each have their own calendar, so Heidelberg can print another order during both steps.

For a print-ready Heidelberg, one continuous reservation covers these phases in order.

| Phase | Productive minutes |
| --- | ---: |
| Cut lithography plates | 10 |
| Load paper onto trolley | 15 |
| Read plates | 10 |
| Mount plates and test colors | 20 normally, 60 with an inspector |
| Wash press | 30 |
| Print with any inline varnish | Job estimate |
| Clean after Pantone on either printed side or varnish | 30 once when applicable |

Heidelberg needs 85 minutes plus the print run, or 125 minutes plus the run with an inspector. Cleanup adds 30 minutes in either case. The machine schedule and operator view show the breakdown. A window too short for the press work requires a revised estimate or a longer window.

When paper cutting is enabled, the Polar can run before printing, between printing and lamination, or after lamination. The default is before printing. Without lamination, both later positions follow printing. Sheet dimensions alone do not add a paper cut. Cutting lithography plates is part of Heidelberg preparation. Final cutting and packing remains a separate service.

### Booking at window approval

For a single paper job, placing its production window on the planning calendar imports its route if necessary and books the whole sequence in one transaction. The same check runs when the planner resizes an unbooked window. The operator can use the resulting machine schedule without an extra manager click. The user setting the window is recorded on the sequence confirmation.

Existing bookings, manually edited sequences and explicit machine choices are preserved. If equipment is unavailable, a deadline conflicts, or a route requires review, the calendar keeps the production window and explains why no new bookings were made. Choose a free window to retry. The minimum duration includes design and plate making when required, fixed press time, the run estimate and at least one minute for each operation without a specified duration. Previously imported routes without paper timing and quotations spanning multiple jobs require review.

## Manager-driven automatic scheduling

1. Select a CEO production order. Review the prefilled stages, suggested equipment, and allocated and remaining duration totals.
2. Adjust each operation's estimated duration or machine as needed using **Edit operation → Save operation**. Use **Move up/down** to determine exact step sequence. Add or delete operations only when the suggested route needs correction.
3. Estimated stage durations can use part of the approved order duration. Select **Schedule this job** or check several jobs and choose **Schedule selected**. The confirmation captures the manager's account, UTC confirmation time and a fingerprint of each stage list.
4. The scheduler considers the earliest permitted CEO start and books the **entire route in sequence**, skipping lunch and CEO-excluded shifts. It searches each eligible machine's occupied intervals, advances past conflicts, and chooses the earliest feasible placement. It checks **the whole route** fits by the CEO deadline. Stage N+1 never starts until stage N ends, even if they run on different machines. One machine cannot run two tasks simultaneously.
5. Once every selected job fits, a serializable SQL transaction replaces its planned bookings and confirms its route. Unselected bookings reserve their existing machine time.
6. After confirmation, operation cards appear on Machine Schedule in Month, Week and Day views and in the machine workload rows. Select or drag the confirmed order to a working hour in Week or Day view to start its route there. A Month date targets 08:00. If the route cannot start at the requested time and fit within its approved window, the existing bookings are preserved.
7. Editing, adding, removing or reordering stages invalidates confirmation and clears that order's **Planned** bookings. The manager confirms again to regenerate the schedule. Released, Running or Completed operations/bookings block such changes to avoid invalidating execution records.
8. While the app is running, it checks for overdue booked work every minute. A late operation reserves more time and pushes affected planned reservations and dependent stages later. Production Manager accounts receive an inbox alert. Conflicts with released, running or completed work keep those bookings in place and generate a review alert. Updated bookings can extend past the approved window displayed on the calendar.

The minute-level values are estimates, not measured actual throughput. Capacity is enforced through half-open booking intervals `[start,end)`: back-to-back bookings on one machine are allowed when the second starts exactly as the first finishes. During lunch and other excluded shifts the CEO clock skips production minutes, but an operation spanning a break still reserves its machine through that span. Different orders can run simultaneously on different free machines.

## Database migration

PR #4 contains two sequential nullable/additive migrations:

1. `20261111090100_AddOperationSequenceConfirmation` — manager confirmation metadata.
2. `20261111091500_AddAutomaticProductionRouteInitialization` — one-time Sales route import flag.

The second migration is **separate** because the first may already have been applied in development. Apply migrations before running the revised application:

```powershell
Update-Database
# or from the project directory:
dotnet ef database update
```

Do not merge the draft PR into main without explicit permission.

## Acceptance checklist (must run in a .NET/SQL Server environment)

- Create one Sheet specification with CMYK printing, lamination, spot UV, die-cutting. Open Machine Schedule. Verify stages and machines were suggested without pressing Add or clicking any calendar slot.
- Create a Roll order with printing and lamination; verify the Nilpeter 1/2 choices and automated earliest-available assignment. Change the press availability and replan. Confirm that the booking switches presses unless a manager selected one explicitly.
- For a six-hour CEO order, enter sequential operation durations totaling six hours, confirm once, and verify the cards appear automatically on the CEO-style Month/Week/Day calendars and the machine workload matrix.
- Place another order on an occupied machine during the first order's slot; confirm that the automatic scheduler shifts it to a later available machine time, or rejects the entire plan if it cannot finish before its CEO deadline. Ensure it never double-books.
- Change an estimated duration or move a stage up/down. Verify old Planned bookings disappear and confirmation is invalidated; confirm again to regenerate the full route, with no same-order parallel steps.
- Remove one suggested operation, reload the page and verify it stays removed. If all stages are deleted, use Restore suggestions explicitly to rebuild the Sales-derived route.
- An unsupported finishing machine shows a REVIEW stage instead of guessing; the manager can assign a machine to that stage manually.
- Try to change a stage that has a Released/Running/Completed booking. The system must block modification.
- Test permissions, English/Persian localization, RTL, Jalali calendar, minute-level input and simultaneous scheduling sessions.

Run the contract checks with `dotnet run --project tests/ContractProcessing.Checks`. Test SQL Server concurrency separately with simultaneous calendar sessions.
