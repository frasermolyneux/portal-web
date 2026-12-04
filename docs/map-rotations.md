# Map rotations

Open **Map Rotations**, choose a rotation, then **Manage** beside its server and
assignment. This server page is the single place to run actions and review activity.
Edit the map list and order on the rotation page.

The single rotation shown in public server details is resolved by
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

## Server administration

Map Manager's **Active Rotations** tab and Server Admin's **Map Control** show
active Portal assignments separately, including custom target variables. Each
playlist names its target variable and config path; active assignment state is
not proof that the server is currently playing that playlist. An available
server-observed rotation remains visible separately.

**Maps on Server** lists every assigned rotation containing a map, with its target
variable and activation state, including inactive assignments. Missing assignment
or rotation metadata is reported as unavailable, not as proof of non-membership.

The **Map Rotations** tab separates map/file evidence from target configuration.
File/configuration health is **not checked automatically** on page load or tab
navigation. Use **Check files and configuration** to start a separate authorized
read-only request. The button is disabled while checks run; after completion,
**Recheck files and configuration** runs them again. Results are not cached or
preserved across page loads. Evidence stays unknown until returned, and a failed
recheck clears previous results rather than implying healthy files or config.
Results are applied only to the same target paths, variables and ordered playlists;
if these change while loading, reload the page rather than displaying stale matches.
Read-only file verification checks required redirect files and sizes, not just
whether a map directory exists. A config match compares the uncommented target
variable's ordered maps and modes (including standard-variable continuations) with
the assigned playlist. This reads the file only, not the running server's variables. Shared
config files are read once and each target is checked independently. Unavailable
evidence stays unknown, and deployment/activation status alone never proves health.
**Files not verified** does not establish that a directory is absent: files can be
incomplete or the required download source can be missing. Built-in maps require
no custom redirect files.
These checks do not repair files, apply config, restart servers or issue RCON writes.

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
