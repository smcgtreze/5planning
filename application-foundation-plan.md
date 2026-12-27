# Lightweight WPF Planning Client — Foundation Plan

## Goal

Create a small Windows desktop client for managing stops, drivers, vehicles, and
weekly/daily plans. The client talks to the C++ server through gRPC; the server
owns shared data and authoritative validation. Keep the client thin, use standard
WPF controls, and avoid introducing a database, elaborate domain framework, or
custom UI toolkit in the client.

## What the requirements imply

- **Driver editor:** driver code, name, optional team code, CRUD, filtering, and
  dated unavailability events with a reason.
- **Vehicle editor:** code, description, type, registration, capacity, dates,
  CRUD, and filtering across the specified fields.
- **Stop manager:** stop details, CRUD, and filtering across the specified fields.
- **Traffic planner:** selectable weekly view, assignments, unavailability
  warnings, and assignment add/change/remove. The server must reject assigning
  an unavailable driver (REQ15–16).
- **Fleet manager:** selected-day view with driver/vehicle timelines, stops,
  interruptions, and capacity-conflict messages.
- **Fleet schedule editing:** move an existing assignment between driver rows
  or to a different time in the daily fleet timeline, subject to server
  validation.
- Editors and planners must show consistent assignments and related data.

The application contract lives in `proto/planning.proto`. It defines the
editor and planning RPC shapes. The C++ server implements editor CRUD, weekly
assignment CRUD, and daily fleet-plan reads with in-memory storage. The local
server binds to loopback with insecure credentials and is suitable only for
development.

## Proposed foundation

### Projects and responsibilities

- **`Planning.Client`** — WPF executable targeting `net10.0-windows` with
  `UseWPF`.
- **`Planning.Contracts` (or a shared proto directory)** — versioned protobuf
  contract generated for both C# and C++. Keep the `.proto` files as the source
  of truth; do not hand-edit generated code.
- **C++ gRPC server** — owns data persistence, business rules, and authoritative
  validation. The storage technology is deliberately outside this client plan.
- **Client boundary** — a small gRPC client/service wrapper isolates generated
  stubs from view models, centralizes endpoint/channel setup, and exposes
  async typed operations. Keep view models screen-focused; use built-in WPF
  binding, `INotifyPropertyChanged`, and simple commands rather than adding an
  MVVM framework initially.

### Initial screens

Use a simple main window with navigation to:

1. **Stops** — searchable `DataGrid`, create/edit form, delete confirmation.
2. **Drivers** — searchable `DataGrid`, create/edit form, unavailability-event
   editor.
3. **Vehicles** — searchable `DataGrid`, create/edit form.
4. **Traffic plan** — week navigation and driver-by-day assignment grid;
   show unavailable events and missing-vehicle warnings, and provide simple
   assignment editing.
5. **Daily fleet** — first render the required schedule as a straightforward
   time-scaled grid with driver rows and assignment blocks; show stops,
   interruptions, and capacity errors. Add drag-and-drop editing as a follow-on
   after schedule semantics and server validation are in place (step 6).

Prefer basic search fields and ordinary forms over a configurable query builder.
Use date pickers and fixed option lists where the requirements call for existing
types/seasons/fuel options; the source of those options must be agreed with the
server contract.

## Delivery sequence

### 1. Lock the minimum contract and solution skeleton

- Use .NET 10 WPF and a configurable local server endpoint for the initial
  foundation. Persistence, identity, authorization, edit conflicts, date
  semantics, and timeline detail are intentionally deferred.
- Keep entity codes mutable. Use stable IDs separately from display codes.
- Put application enum definitions in the shared `planning.proto` contract so
  the C# client and C++ server use one source. Add specific enum values only
  after their canonical option lists are available.
- Define list/create/update/delete operations for stops, drivers, and vehicles;
  unavailability-event operations or inclusion in driver updates; week/day
  plan reads; and assignment add/change/remove.
- Include stable entity IDs and use gRPC status errors for operation failures.
  Leave date/time interpretation deferred. Keep RPC payloads aligned with the
  application operations.
- Create the WPF project, generated C# client stubs, configuration for the
  server endpoint, and a minimal connection/status display.

**Exit check:** the WPF app starts, connects to a local C++ server over gRPC,
and displays a clear connection or RPC error instead of silently appearing
empty.

### 2. Establish the data-management pattern

- Implement one vertical slice (stops): list, filter, create, edit, delete, and
  refresh using a `DataGrid` and a small form.
- Reuse the same interaction pattern for drivers and vehicles, including
  validation of required fields and unique codes on the server.
- Keep filtering client-side for the current result set initially. Add
  server-side paging/search only if actual data size or response time requires
  it.
- Keep UI calls asynchronous and disable the relevant action while a request is
  in flight. Show operation errors near the screen/action.

**Exit check:** all three editor screens perform round trips to the same server
data, and edits are visible after navigating away and back.

**Status:** Implemented as an initial in-memory CRUD slice. Search covers all
loaded fields client-side. Persistence and canonical enum values remain
deferred. To keep this first UI slice small, form and screen event logic lives
in the main window code-behind; extract view models if the screens gain more
shared behavior.

### 3. Add weekly assignments and rules

- Implement the weekly driver/day grid, previous/next week, and explicit week
  selection.
- Add assignment create/change/remove actions and show driver unavailability
  and missing-vehicle warnings.
- Display the server's assignment rejection details beside the traffic-plan
  actions and refresh the weekly plan after a rejected update.
- Treat the server response as authoritative for unavailability and overlapping
  events. The client may prevent an obviously invalid action for usability, but
  must still handle a server rejection and refresh stale data.
- Ensure editor updates and planner results read the same server-side entities.

**Exit check:** an assignment survives a refresh, appears consistently in the
planner, and an unavailable driver cannot be assigned even if the client-side
warning is bypassed.

**Status:** Implemented with weekly navigation, assignment CRUD, driver
unavailability events, and server-authoritative assignment validation.

### 4. Add daily fleet view and finish the foundation

- Request the selected day's fleet plan from the server.
- Render driver rows and time-scaled assignment blocks, with vehicle code,
  scheduled stops, entry/exit indicators, interruptions/reasons, and a visible
  capacity-conflict list.
- Keep the view read-only initially; defer drag/drop, animations, and advanced
  zooming unless users confirm they are essential.
- Add focused tests for protobuf compatibility/contract behavior, view-model
  loading and error states, and assignment validation; manually verify the
  layout with representative short and long schedules.

**Exit check:** the daily fleet view covers the listed requirements at a basic
usable level and surfaces server errors/conflicts clearly.

**Status:** Implemented a selected-day server read and a read-only 24-hour
timeline with driver/vehicle rows and all-day assignment placeholders. The
current assignment model has no time, stop sequence, interruption, or passenger
load data, so entry/exit indicators, stop segments, interruption reasons, and
capacity evaluation remain pending. Focused test infrastructure and manual
layout validation with representative schedules also remain pending.

### 5. Add detailed fleet schedules and verification

- Agree on schedule semantics before changing the contract: service-day
  boundaries, time zone, assignments spanning midnight, stop ordering and
  times, entry/exit meaning, interruption intervals/reasons, passenger loads,
  and vehicle capacity rules.
- Extend the protobuf contract compatibly with the agreed schedule details.
  Ensure assignment create/change and daily-plan reads use the same
  server-owned data.
- Implement server validation for schedule chronology and overlapping driver
  or vehicle use, and calculate capacity conflicts from passenger-load and
  vehicle-capacity data. Return conflict descriptions through the daily-plan
  response.
- Replace all-day placeholders with time-scaled assignment blocks. Divide
  blocks at scheduled stops, show stop names/codes and entry/exit indicators,
  and render service interruptions with their reasons.
- Add focused tests for protobuf compatibility, server assignment/schedule
  validation and conflicts, and client daily-plan loading/error/display states.
  Manually verify short and long schedules, midnight-crossing schedules, empty
  days, interruptions, and capacity-conflict cases.

**Exit check:** Implemented schedule semantics and compatible protobuf fields;
server validation covers chronology, resource overlap, midnight-crossing
intervals, interruptions, stops, and passenger loads; and the WPF daily view
renders time-scaled blocks, stops, interruptions, and capacity conflicts.
The C++ CTest target is present for date and overlap checks.

### 6. Add drag-and-drop editing to the daily fleet view

- Define the first supported gestures: move a whole assignment to another
  driver's row, shift it horizontally while preserving its duration, or do
  both in one move. Also allow resizing the assignment interval by dragging
  only its start edge or end edge; dragging the middle continues to move the
  whole assignment and never resizes it. Keep stop reordering and vehicle
  changes out of drag-and-drop unless separately specified. Use a 15-minute
  snap increment. A resize handle is available only when that endpoint is
  visible on the selected day's 24-hour timeline, and the resized endpoint
  must remain on that timeline; assignments may still extend past midnight
  when their other endpoint is outside the visible day.
- On a horizontal move, shift the assignment's stops, interruptions, and
  passenger-load intervals by the same time delta; preserve their durations,
  ordering, IDs, and other assignment data. On a row move, change only the
  driver. Reject drops outside valid timeline/resource targets without
  modifying the plan.
- On a resize, change only the selected assignment endpoint and keep the
  opposite endpoint fixed. Keep stop, interruption, and passenger-load times
  fixed (do not stretch or shift them); if any related interval no longer fits
  inside the resized assignment or the resulting schedule is otherwise
  invalid, let server validation reject the change and restore the displayed
  plan. Enforce a positive assignment duration and the 15-minute snap and
  selected-day-axis boundary rules.
- Send the resulting complete assignment through the existing server-owned
  update operation (extend the contract only if it cannot express the move).
  Keep all existing schedule, availability, overlap, and capacity checks
  authoritative on the server; do not treat a visually valid drop as approval.
- Provide a clear drag preview and target row, cancel with Escape, and show a
  pending state while saving. On success, refresh or apply the server-returned
  assignment. On rejection, show the server reason and reload the daily plan so
  the displayed schedule returns to authoritative state. Disable editing while
  the plan is loading or a save is in flight, and retain a non-drag editing
  path for accessibility.
- Add focused tests for drop-to-driver and time conversion/snapping, shifting
  related schedule intervals, resizing either endpoint while preserving the
  opposite endpoint and related interval times, invalid/zero-duration resizes,
  invalid targets, and server rejection/success refresh behavior. Manually
  verify midnight and service-day boundaries, overlapping-resource and
  unavailable-driver rejections, capacity conflicts, canceling a drag, and
  resizing each visible endpoint.

**Exit check:** Supported moves and start/end resizes update the intended
assignment through the server; moves preserve and shift related schedule
times, resizes preserve the opposite endpoint and do not modify related
schedule times, accepted changes appear consistently after refresh, rejected
changes leave no stale client-side edit, and users receive clear feedback for
both outcomes.

**Status:** Implemented with 15-minute drag snapping, target-row preview,
Escape cancellation, whole-assignment driver reassignment, and time shifts that
preserve stops, interruptions, and passenger-load intervals. Client tests cover
snapping and midnight-crossing interval shifts. A WPF smoke test confirmed a
combined driver/time move persisted and refreshed from the server. Manual
resize gesture, rejection, and Escape verification remain. Start/end edge
resizing is implemented with snapping, a fixed opposite endpoint, unchanged
related schedule times, and local positive-duration checks; server validation
remains authoritative for schedule constraints.

## Deliberate shortcuts

- No client-side database, offline mode, caching layer, dependency injection
  framework, elaborate navigation framework, or general-purpose form builder.
- No custom component library. Use stock WPF controls and simple grid/block
  rendering; drag-and-drop is a follow-on after the read-only timeline and
  schedule validation are complete (step 6).
- No client reimplementation of authoritative business rules. Keep only
  lightweight usability checks in the UI and validate on the server.
- Avoid premature performance work until representative application payloads
  show a need.
- Configure local development with an explicit loopback endpoint. Use TLS and
  an agreed authentication approach before connecting across an untrusted
  network; do not carry local development's insecure transport into deployment.

## Deferred decisions

- Persistence, identity, authorization, edit conflicts, delete behavior, date
  range semantics, time zones, and service-day boundaries remain deferred.
  Detailed fleet timeline data and behavior are tracked in step 5.
- Entity codes are mutable; use stable IDs for references.
- Enum types are declared in `proto/planning.proto`.
  Their allowed values remain unspecified until canonical option lists are
  provided.
