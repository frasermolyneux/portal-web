# Authorization Model

This document explains **how** the portal's authorization model works. For the exact role-to-permission mappings, the implementation is the source of truth — see the [Key Implementation Files](#key-implementation-files) section.

## Policy Naming Convention

All policies follow a `{Domain}.{Action}` naming pattern (e.g., `AdminActions.Create`, `GameServers.Credentials.FileTransport.Read`). Policy name constants are defined in `AuthPolicies.cs` and registered via `PolicyExtensions.AddXtremeIdiotsPolicies()`. Each policy maps to a marker requirement class and a corresponding authorization handler.

## Role Hierarchy

Role claims are synced from the forum by the `portal-sync` service and follow this hierarchy (highest to lowest):

1. **SeniorAdmin** — global access across all domains and game types
2. **HeadAdmin** — game-type scoped; inherits GameAdmin capabilities plus elevated actions (reassign, lift without ownership, credential access)
3. **GameAdmin** — game-type scoped; standard admin actions
4. **Moderator** — game-type scoped; limited to observations, warnings, kicks, and chat viewing

Higher roles implicitly inherit the capabilities of lower roles within their game type scope. SeniorAdmin is the only role with unrestricted global access.

## Dual-Path Authorization

TeamSpeak query credentials use `GameServers.Credentials.TeamSpeak.Write`,
restricted to SeniorAdmin/Webmaster by the authorization handler. HeadAdmin
scope and direct permission grants do not authorize this policy. The settings
section and its independent antiforgery-protected save action apply only to
TeamSpeak3 servers.

Most authorization handlers check **both** paths, and access is granted if **either** succeeds:

1. **Role claims** — Automatically synced from forum group membership. These provide baseline access scoped to one or more game types.
2. **Additional permissions** — Manually assigned `{Domain}.{Action}` claim types with game or server scoping. These allow fine-grained access beyond a user's role (e.g., granting `GameServers.Admin.Rcon` for a specific game without a full GameAdmin role).

A user's effective permissions are the **union** of their role-based access and any directly granted additional permissions.

## Resource-Based Scoping

Authorization checks are not simply "does the user have role X." Handlers evaluate the **resource context** passed alongside the policy, which determines the scope of the check:

### Game-Type Scoped

Most policies are scoped to a `GameType`. A HeadAdmin for COD4 can only exercise HeadAdmin-level permissions against COD4 resources, not resources belonging to other game types.

`ChatLog.ReadServer` checks the resolved player's or server's game type for player
chat, server chat, and chat-message permalinks. Scoped roles and direct grants do
not authorize a different game; a permalink without a resolved server is denied.
Potential-access checks use `PotentialAccessProbe` instead of a missing resource.
Game-specific `ChatLog.Read` and `ChatLog.Lock` checks also apply the game scope.
The existing all-game chat read has a resource-less policy check and still allows
game-scoped game administrators and direct grants to read across games.

### Server Scoped

Some additional permissions are scoped to a specific game server (identified by GUID). For example, a user can be granted `GameServers.Credentials.FileTransport.Read` for a single server without access to file transport credentials for other servers in the same game type. Server-scoped checks typically appear as `(GameType, Guid)` resource tuples.

### Ownership-Based

Certain actions require the user to be the **owner** (creator) of the resource. For example:
- A GameAdmin can edit or lift their **own** admin actions but not those created by other admins.
- A user can delete their **own** uploaded demos.

HeadAdmin and SeniorAdmin are generally exempt from ownership requirements.

### Composite Checks

Handlers often combine multiple checks. For example, `AdminActions.Edit` checks:
1. SeniorAdmin (always succeeds), then
2. HeadAdmin for the game type (succeeds without ownership), then
3. GameAdmin/Moderator for the game type **and** ownership of the specific action, then
4. Direct permission grant as a fallback

## TeamSpeak

`Voice.Read` (elevated channel tree) and `VoiceProfiles.Read` (voice client
listing and profiles) require SeniorAdmin, Webmaster or HeadAdmin of any game.
Neither is assignable as an additional permission. See [TeamSpeak](teamspeak.md).

## Portal Profile Archival

`Users.Archive` is restricted to SeniorAdmin/Webmaster and is not assignable as
an additional permission. It requires a resolved target profile and rejects
self-archival by profile ID or forum ID. The confirmation POST rechecks that the
upstream forum API returns `404 Not Found`; other errors never establish deletion.
Archival preserves historical attribution but excludes the profile from active
API results and synchronization. Local sign-in is locked and its security stamp
is invalidated; existing cookies expire at the normal 15-minute validation boundary.
An incomplete local Identity update is surfaced and can be retried from the same
confirmation URL without rearchiving the profile.

## Server File Browser

The server file browser is authorized according to the feature configuration being
updated, not by access to file-transport credentials. Its API accepts only these
allow-listed purposes:

| Purpose | Required authorization resource and policy |
| --- | --- |
| `game-server-configuration` | Resolved server `GameType`: `GameServers.Write` |
| `file-transport-configuration` | Resolved server `GameType`: `GameServers.Write` and `GameServers.Credentials.FileTransport.Write` |
| `screenshot-configuration` | Resolved server `GameType`: `GameServers.Write` and `GameServers.Admin.Screenshots.Configure` |
| `map-rotation-assignment` | Resolved `(GameType, GameServerId)`: `MapRotations.Deploy` |
| `map-rotation-import` | Resolved server `GameType`: `MapRotations.Write`, and resolved `(GameType, GameServerId)`: `MapRotations.Deploy` |

The server and its game type are resolved server-side; clients cannot provide a
policy name or game type. File transport must be enabled with a supported
transport type before browsing.

Credential configuration remains protected by the file-transport credential
policies. Browser access exposes remote directory metadata (names, paths, sizes,
and modified timestamps) for an authorized server, but never stored credentials
or file contents.

Rotation import reads a selected `.cfg` through the existing Files API and only
returns parsed rotations to the preview. It does not expose a raw file-download
endpoint or require access to stored file-transport credentials.

## PolicyTagHelper

The `PolicyTagHelper` enables policy-based conditional rendering in Razor views:

```html
<div policy="@AuthPolicies.GameServers_Read">Only visible with GameServers.Read</div>
<a policy="@AuthPolicies.AdminActions_Create" policy-resource="@gameType">Create Action</a>
```

The `policy-resource` attribute passes a resource (typically a `GameType`) to handlers for scoped authorization checks. Elements are suppressed entirely if authorization fails.

## Potential Access Checks (PotentialAccessProbe)

Resource-scoped policies require a concrete resource (e.g., `GameType`) to evaluate role-based access. But some scenarios need to answer **"can this user potentially perform this action for ANY resource?"** — for example, showing a Create button on an Index page before a specific game type is known.

### The Problem

Calling `AuthorizeAsync` without a resource leaves the resource as `null`. Handlers treat `null` as **fail-closed** — role-based branches that need a `GameType` do nothing, so only SeniorAdmin and direct permission holders pass. This is correct for security (missing resources should deny, not allow), but too restrictive for UI gating.

### The Solution

Pass `PotentialAccessProbe.Instance` as the resource. Handlers recognise this sentinel and check whether the user holds **any** game-scoped role that could satisfy the policy:

```csharp
// Controller — gate a GET Create action
var canCreate = await authorizationService.AuthorizeAsync(
    User, PotentialAccessProbe.Instance, AuthPolicies.MapRotations_Write);
if (!canCreate.Succeeded) return Forbid();
```

```html
<!-- View — conditionally render a Create button -->
<a policy="@AuthPolicies.MapRotations_Write"
   policy-resource="@PotentialAccessProbe.Instance">Create</a>
```

### How It Works

Each composite method in `BaseAuthorizationHelper` has three branches:

| Resource                     | Behaviour                                 |
| ---------------------------- | ----------------------------------------- |
| Concrete (`GameType`, tuple) | Checks role for that specific game type   |
| `PotentialAccessProbe`       | Checks if user holds any game-scoped role |
| `null`                       | Does nothing (fail-closed)                |

`CheckDirectPermissionGrant` already handles all three — it checks for a scoped permission when a resource is present, and for **any** permission claim when no resource is provided.

### When to Use Each Pattern

| Scenario                       | Resource to Pass                                    | Example                                        |
| ------------------------------ | --------------------------------------------------- | ---------------------------------------------- |
| Action on a known resource     | The resource (`GameType`, `(GameType, Guid)`, etc.) | Edit button in a Details view                  |
| UI gate before resource exists | `PotentialAccessProbe.Instance`                     | Create button on Index page, GET Create action |
| Non-resource-scoped policy     | Nothing (omit `policy-resource`)                    | Tags.Write, Dashboard.Read                     |
| Data filtering (what to show)  | N/A — use `ClaimedGamesAndItems`                    | Index action fetching records                  |

## Key Implementation Files

These files are the **source of truth** for all authorization behaviour:

| File                                       | Purpose                                                            |
| ------------------------------------------ | ------------------------------------------------------------------ |
| `Auth/Constants/AuthPolicies.cs`           | All policy name constants                                          |
| `Auth/Requirements/AuthRequirements.cs`    | Marker requirement classes (one per policy)                        |
| `Auth/PotentialAccessProbe.cs`             | Sentinel resource for "can user potentially do X?" checks          |
| `Auth/Handlers/BaseAuthorizationHelper.cs` | Shared claim group definitions and common check methods            |
| `Auth/Handlers/*AuthHandler.cs`            | Per-domain authorization handlers with exact role→permission logic |
| `Extensions/PolicyExtensions.cs`           | Policy registration wiring                                         |
| `Helpers/PolicyTagHelper.cs`               | Razor tag helper for conditional rendering                         |

All paths are relative to `src/XtremeIdiots.Portal.Web/`.
