# Taking devices off circuits and circuits off panels

Two `electrical` write tools complete the circuit family (create, add, move, reassign panel). Both need approval, run
in one transaction (one Revit Undo) and accept `document` for a non-active project.

## `revit_remove_elements_from_circuit`

Takes elements off the circuit(s) they are on and leaves them uncircuited. To put them on another circuit instead, use
`revit_move_elements_between_circuits`.

| Argument | Meaning |
|---|---|
| `useSelection` / `elementIds` / `category` + `filters` | Which elements (same sources as the other circuit tools; `limit` default 500). |
| `circuitId` | Only remove membership of this circuit. 0 (default): every circuit each element is a load of. |
| `allowCircuitDeletion` | Revit deletes a circuit that loses its last element. Default `false`: such a removal is refused for that circuit; the element still leaves any other circuit it is on. `true`: the removal goes ahead and the circuit is listed in `deletedCircuitIds`. |

Per element the result says `removed` (with the circuit ids it left), `skippedElements` (not on the circuit asked for,
so a repeat call is harmless and reports success) or `rejectedElements` (no MEP model or electrical connector, a removal
that would empty a circuit, or Revit's own error). Each element is removed in its own sub-transaction, so one Revit
refuses stays where it was.

A panel can be taken off the circuit that feeds it this way too: it is a load of that circuit.

## `revit_disconnect_circuit_panel`

`circuitIds`: the circuits to disconnect from their panel (Revit's *Disconnect Panel*). Each circuit keeps its elements
but loses its panel and circuit number; `disconnected` lists the old panel name and circuit number per circuit so the
change can be reported or reversed with `revit_reassign_circuit_panel`. A circuit with no panel is skipped; an id that
is not a circuit is rejected.

## Plans and checkpoints

Both tools classify as *modifying* for `revit_plan_submit` (circuits and wires are incidental categories there). A
circuit Revit deletes after `allowCircuitDeletion=true` is a deletion: take a checkpoint first
(`revit_checkpoint_create`) if the user may want to review it. Under an approved plan any deletion breaks the envelope,
so `allowCircuitDeletion=true` is always rolled back there with `plan_envelope_violated`: call it outside the plan, with
its own approval, and do not retry it inside one.

The planning logic (`RevitMCP.Addin/Electrical/CircuitRemovalPlanner.cs`) is pure and unit tested in
`CircuitRemovalTests`; the Revit calls (`ElectricalSystem.RemoveFromCircuit`, `ElectricalSystem.DisconnectPanel`) are
the same on Revit 2024 and 2026.
