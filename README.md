# Sous Chef

Sous Chef plays Overcooked! 2 through the game's local player controls. Give
Player 2 a task, let a teammate decide how to help you, or let two chefs run
the whole kitchen.

## Run locally

On macOS, open Steam and quit Overcooked! 2. With the Steam version installed
and Python 3.12+ available, run `python3 scripts/install.py` from the repo
root. Repeat this step after changing the plugin or worker.

Choose one launch command. The default stays in assistant mode.

| Command | Player 1 | Player 2 |
| --- | --- | --- |
| `python3 scripts/launch.py` | You | Follows your requests |
| `python3 scripts/launch.py --auto` | Autonomous | Autonomous |
| `python3 scripts/launch.py --auto-assist` | You | Chooses work based on the orders and what you're doing |

Use **Split Controller** to add the second local player, then enter an
**Arcade → Couch** kitchen. You handle the menus. The automatic modes start
in the round and need no harness, API key, or Jev calls.

- **Assistant mode** uses `python3 -m harness.server --local-only` in another
  terminal. Open the [browser controls](http://127.0.0.1:8765). To enable
  typed or spoken requests, copy [`.env.example`](.env.example) to `.env`,
  set `JEV_API_KEY`, restart the harness and choose **Enable typed Jev
  commands** or **Enable microphone**. Voice requires macOS 27+ and Xcode
  27's Swift tools.
- **Automatic modes** expose the chefs' jobs, reservations, deferred orders
  and recent decisions under `autonomy` in `python3 -m clients.actions status`.
  Run `python3 -m clients.actions stop` to release the controlled seats for
  the rest of the round. The next kitchen starts fresh. Relaunch without
  flags to return to the assistant.

## How it works

```mermaid
flowchart LR
    U[Browser controls] --> H[Python harness]
    H <-->|Optional request interpretation| J[Jev]
    subgraph P[In-game plugin]
        K[Live kitchen] --> A[Autonomous planning]
        K --> H
        H -->|Validated tasks| S[Task scheduler]
        A -->|Assignments per chef| S
        S --> N[Pathfinding and native inputs]
        N --> K
    end
```

- Each ticket creates its own demand. The planner checks ingredients,
  partially assembled dishes, equipment and clean plates before deciding
  what to prepare. A human's held item or active chopping work counts once.
- The dispatcher compares pairs of compatible assignments. It prioritizes
  hazards and finished food, then weighs the time left on each ticket
  against the remaining work and travel. Chefs reserve items and stations,
  share prep, and hand off food across divided kitchens.
- Each chef executes through the existing scheduler and physics-checked
  navigator. A changed ticket, blocked route or lost ingredient can trigger
  reassignment.
- In moving kitchens, each chef tracks counters relative to the floor
  underfoot. The chefs learn when a counter returns and how long it stays
  in reach. The sender checks for enough time to load it. The receiver
  can put down an ingredient and walk to the last pickup spot before a
  finished dish arrives. Pickup still requires a live route and a matching
  dish. The first trip or a missed stop can delay service.
- The planner uses the existing recipe support for fixed ingredients,
  chopping, cooking and mixing. It skips unsupported recipes such as
  those with optional branches.

## Test a headless round

With Steam open, use an isolated runtime and an unused port range. The
simulator builds from the current checkout. This example pauses during
concurrent work, starts a kitchen fire and requires three deliveries.

```sh
python3 scripts/native_simulator.py --runtime .local/auto-test start \
  --auto --level s_sushi_1_2 --port-base 39220
python3 scripts/autonomy_audit.py --runtime .local/auto-test \
  --output .local/audit-trial1 --level s_sushi_1_2 --deliveries 3 --pause --fire
python3 scripts/native_simulator.py --runtime .local/auto-test stop
```

Use a fresh output directory for each audit. `report.json` records the
game server's delivery count. `trace.ndjson` captures the individual jobs
and resource claims used to check for conflicts. Add `--full-round --timeout
350` to the audit to check automatic release at round end. Use `--spoil`
in a kitchen with a cooker and a bin to ruin one active batch and check
that the same utensil is emptied and any resulting fire is out. For a human
handoff trial, start with `--auto-assist --level s_sushi_1_1` and use
`--level s_sushi_1_1 --partner-ingredient SushiFish --partner-handoff --pause`
in place of the fire trial options.

To investigate a stall, start with the chef's `deferred` reasons if idle.
For an active job, compare `stalledSeconds` with the most recent assembly
decision, target ID and navigation state in the trace. A chef waiting for
food to cook can go several seconds without issuing a new input. Check
`report.json` for the actual server score and `end-of-round.json` for any
remaining claims after a full round.

For a moving counter, `access.outgoing` in the trace shows the estimated
seconds until it reaches the other chef (`arrivalSeconds`) and the time
left to load it (`loadingSeconds`). The loading estimate stays `null`
until the chef observes a full stop. Look for `meet_incoming_dish` when
the receiver starts heading to the pickup spot.
