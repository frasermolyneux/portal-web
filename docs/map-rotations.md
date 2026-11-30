# Map rotations

Open **Map Rotations**, choose a rotation, then **Manage** beside its server and
assignment. This server page is the single place to run actions and review activity.
Edit the map list and order on the rotation page.

The current rotation shown in server details and Map Manager is resolved by
Repository: a successfully applied Portal-managed rotation takes precedence,
otherwise the latest server-observed `sv_mapRotation` snapshot is shown.
If neither is available, no current rotation is shown; recent play history is
not used as a substitute. An observed snapshot can lag the running server and
cannot be edited, assigned or deployed as a Portal-managed rotation. Map packs
include only available custom map files.

Public map rotations and server details also show separately applied CoD5 small,
medium and large Portal-managed variants, labelled with their rotation name and
configuration variable. These do not identify which playlist is currently live.
Each variant has its own map-pack link; a variant-only server requires an explicit
variant selection. Packs include only that variant's available custom map folders,
once per folder even when its playlist repeats maps or uses multiple modes.
Removed or no-longer-eligible variants cannot be used through an old download link.

Rotation entries retain their order, including repeated maps. An entry can
specify its own game mode; a blank entry mode inherits the rotation's default.

## Importing rotations

Upload or paste a config, or choose **Read config from a game server** and
browse to its `.cfg` file (up to 1 MB). Server import requires rotation-write
permission and deploy permission for that server. Both paths use the same preview
and confirmation; importing does not assign rotations or change server files.
When a rotation specifies game modes, give the first map a preceding `gametype`;
otherwise its mode cannot be preserved and that rotation is not imported.

## Everyday actions

| Action | Use it to |
| --- | --- |
| **Apply rotation** | Repair files, then apply the selected configuration. |
| **Verify files** | Check required files are present and correctly sized, without changing configuration. |
| **More actions > Repair files** | Fix missing or incomplete files without changing configuration. |
| **More actions > Reapply configuration** | Update this assignment's configuration targets. |
| **More actions > Deactivate** | Clear this assignment's linked rotation configuration. |
| **More actions > Unassign** | Remove an inactive assignment, keeping map files and the rotation library. |

## Assigning a server

COD4 and COD4x share compatible maps and rotations. Either rotation type can be
assigned to either server type; operations still use the server's actual type.

Choose the server and its normal rotation config file. Select **Also update AACP
map picker** and supply the **AACP config file** to maintain `scr_aacp_maps_1`
alongside `sv_maprotation`. The option belongs to this server assignment, not to
the rotation library. Both configuration targets are saved atomically.

Saving a server assignment automatically marks a **Draft** or **Testing** library
entry as **Published**. Published and Archived entries are left unchanged. This
does not apply configuration or upload maps; run **Apply rotation** for that.

If saving is rejected, the form explains the action needed and retains your
selections. Unexpected service failures include a reference for investigation;
refresh the rotation before retrying to check whether the save completed.

A matching normal/map-picker pair is shown as one server row and one Manage
page, only when both rows have the same rotation ID and server ID. All actions
operate on this pair with one request. Files are shared: Apply/Repair do not
transfer the same map once per configuration. Each target's configuration status
and errors remain visible. Bookmarks to the child target lead to the same hub.

To disable AACP, **Deactivate** first and wait for successful completion, then
uncheck the option in **Edit settings**. Unchecking does not clear active server
configuration; the request is rejected instead. Unassign requires all targets
to be inactive with no work in progress and retains server map files.

**Advanced** options retain standalone/custom slots (including small, medium,
large and other AACP variables). These, different rotations, and removed history
remain separate; matching names never combine rotations.
Ambiguous duplicate standard targets are inspectable but block new actions until
an administrator resolves them.

Actions do not restart game servers. A deliberately required restart is a
separate Server Admin operation.

## Reading results

**Files** and **Configuration** are separate results. **Update needed** means the
rotation changed since that part was last applied; internal version counters
remain in use but are not shown. Verification establishes presence and size,
not checksums, successful game loading, or the running server's current values.

Activity includes both targets' histories, opens while work is running and collapses to the latest result
afterwards. Expand it for previous results, errors, and technical tracking details.
Positive messages such as already-verified files are not failures.

**Cancel** requests a safe stop after the current step. Wait for the recorded
result; an acknowledgement is not completed cancellation. If progress is
unavailable, refresh. If a finished action leaves the assignment busy, ask a
portal administrator to investigate rather than resetting state or unassigning.
Removed assignment history is retained for 90 days.

If verification unexpectedly requires unrelated files, inspect the source in
**Map and mod downloads / Maps Manager** before repairing. Correct the source,
not just its SQL catalogue copy, which is refreshed from the redirect.

## Maintenance boundaries

Sync owns operation and assignment lifecycle state under a server-wide lock.
Portal submits requests and reads results; it does not finalise or reset state.
Keep internal deployment/activation versions and replay-compatible legacy
orchestrations: hiding UI counters is not permission to remove those safeguards.
