# Forum integration

The versioned contract is described in [forum-integration-openapi.yaml](forum-integration-openapi.yaml).
Requests originate from `https://www.xtremeidiots.com` or `https://test.xtremeidiots.com`.
Use `credentials: "include"` for Portal sessions. Banner HTML is configured by Portal
administrators and should be treated as HTML, not plain text.

Use the no-store `GET /api/integration/v1/session` response to decide which
protected shortcuts to show. The `capabilities` object contains three booleans:

| Field | Portal destination | Required policies |
| --- | --- | --- |
| `players` | `/Players` | `Players.Read` |
| `serverAdmin` | `/ServerAdmin` | `GameServers.Admin.Read` |
| `chatLogs` | `/ServerAdmin/ChatLogIndex` | `GameServers.Admin.Read` and `ChatLog.Read` |

All three are false for guests. Show a shortcut only when its field is `true`;
missing fields do not grant access. These flags describe access to the landing
pages, not permission to read individual resources or perform mutations.

Moderation `actionUrl` is a Portal-relative link to the individual action's edit
page, or `null` if the caller cannot edit that action. The destination checks
authorization independently. Resolve it against the configured Portal origin.
Game icons use `/images/game-icons/{gameType}.png` (`Unknown.png` as fallback).
Use `/images/noimage.jpg` for a missing map image, `/MapDownloads` for the
download catalogue, and `/MapDownloads?rotation={gameServerId}` for a configured
server rotation's ZIP landing page.

`GET /api/integration/v1/maps` adds `downloadUrl` to each map. Resolve a non-null
Portal-relative URL against the configured Portal origin; omit the Download
button when it is null. The link requires a supported game, a non-built-in map
and a recorded file associated with its Portal download destination. COD4/COD4x
and COD5 require a file under the map's redirect directory. COD2 requires a file
in the shared main directory whose filename contains the map name, matching the
download page's filename search. These are recorded Repository associations,
not live availability checks, and can become stale. Null means unavailable or
unknown, not proof that no file exists. Existing paging and error behavior are
unchanged.

`GET /api/integration/v1/servers` is anonymous and no-store. It returns `servers`
in configured server-list order, excluding servers not enabled for the public
list. Each item has `gameServerId`, plain-text `title`, `gameType`, `hostname`,
`queryPort`, `isOnline`, `currentPlayers`, `maxPlayers`, `currentMap`, `mod` and
`lastUpdated`. Live fields are null when there is no status; a status is a
snapshot and `lastUpdated` does not guarantee freshness. A required dependency
failure returns 503.

`GET /api/integration/v1/servers/{id}/players` is anonymous and no-store. Its
`data` array has `num`, `name`, `score`, `ping`, `countryCode`, `countryName`,
and `currentSessionObservedSeconds`. The duration is seconds between the
recorded session start and last confirmed presence, not a ticking clock. It
includes intervals between observations and unknown-map time; it is null for
unmatched, ambiguous, stale or otherwise unverified sessions. Missing or private
servers return an empty array; required data failures return 503.

`GET /api/integration/v1/servers/{id}/player-count-history` is anonymous and
no-store. It returns `state` (`available` or `stale`), `observedAtUtc` and
`points` with `timestamp` and `playerCount`. These are actual samples from the
last 48 hours at fetch time, not interpolated counts; an empty array means no
samples, not zero occupancy. Cached stale data may cover an earlier 48-hour
window. `order=asc` (the default) returns oldest first; `order=desc` returns
newest first. Tied timestamps are ordered by player count ascending, and tied
or identical samples are retained, not deduplicated. Private or missing servers
return 404 and unavailable history returns 503.

These three endpoints accept `offset` (default 0, nonnegative) and `take`
(default 200, between 1 and 200). Follow `nextOffset` until it is null to read
all available pages. Invalid parameters return 400. Each page is an independent
live view, not a consistent snapshot: changes between requests may cause
duplicates or omissions. Refresh the collection when necessary. These limits
bound response arrays, not upstream requests or memory use. For banners needing
the latest history, request `order=desc` and use the first page; continue using
`nextOffset` only if older samples are needed.

`GET /api/integration/v1/playtime-totals` requires Dashboard.Read and is
no-store. `fromUtc` is the Unix epoch, `toUtc` is the query end, and
`measuredSeconds` and `unknownMapSeconds` are recorded known-map and unknown-map
segment durations respectively. Known bots are excluded and unclassified
sessions are included; `unclassifiedPlayerSeconds` overlaps both duration
categories and must not be added to them. `dataThroughUtc` is the latest
observation timestamp, or null if no observation exists; it is not proof of
complete coverage. `coverage` is always `unknown`, `state` is `available` or
`stale`, and `observedAtUtc` is when the cached aggregate was fetched. Missing
data returns 503, never a fabricated zero. Recorded durations are not guaranteed
complete and do not necessarily represent lifetime play.

`GET /api/integration/v1/playtime-leaderboard?take=10` requires Dashboard.Read
and is no-store. `take` must be between 1 and 100. The response has `entries`,
`trackingCoverage`, `dataThroughUtc`, `state` and `observedAtUtc`. Each entry
contains `rank`, `playerId`, nullable `username`, `gameType`, `measuredSeconds`,
`unclassifiedPlayerSeconds` and `humanOnlyCoverage`. Measured seconds are
retained known-map session segments, ranked descending with player ID as a
tie-breaker. Known bots are excluded and unclassified sessions included;
unclassified seconds are part of measured seconds. The boolean indicates bot
classification for these recorded segments, not complete tracking coverage.
Tracking coverage is `unknown`; `dataThroughUtc` is the latest accepted
observation, not a completeness guarantee. `state` is `available` or `stale`;
`observedAtUtc` is the aggregate fetch time. A required unavailable dependency
returns 503 when no cached result exists.

Rows require game-scoped Players.Read and are filtered after the global top
`take` are selected. Rank remains the original global position; an empty or
short list does not imply no other players exist. Nullable usernames and
tracking gaps must not be interpreted as zero playtime.

`GET /api/integration/v1/server-admin` requires `GameServers.Admin.Read` and
returns a private, no-store `servers` array matching the Portal index (up to 50
agent-enabled servers). Each row contains `title` (plain text), `gameType`,
`hostname`, `queryPort`, nullable `currentPlayers`, `maxPlayers`, `currentMap`
and `mod`, plus Portal-relative `consoleUrl`, `chatLogUrl` and `manageMapsUrl`.
The optional links are null unless the destination policy permits them. The
Console and row policy uses the existing Server Admin see-all access model;
ChatLog and Manage Maps use their existing destination policies. Missing live
status for a server is represented by null fields. A failed required dependency
returns 503, not fabricated counts. Guests receive 401 and authenticated
callers without access receive 403.

`GET /api/integration/v1/siege-mode` returns the authenticated `portalUser.displayName`,
`defaultDurationMinutes`, and authorized `servers`. Each server includes
`gameServerId`, `name`, `gameType`, `canActivate`, a Portal-relative `portalUrl`,
and nullable `currentSession` with `sessionId`, `startedAtUtc`, `expiresAtUtc`
and `mode`. The list includes only servers the caller can administer under the
Siege Mode policy (Senior Admin, Webmaster or game-scoped Head Admin).

To activate, confirm the Portal user, production server, displayed duration and
explicit mode, then send `POST /api/integration/v1/siege-mode/servers/{gameServerId}/activate`
with JSON `{"mode":"DryRun","expectedDurationMinutes":240}` or mode `Enforce`.
The duration is a confirmation precondition, not an override. Include credentials
and the antiforgery header returned by `/session`. A 409 means the session or
duration changed: reload and require a new confirmation. Mode and duration are
validated after server lookup and authorization: an unauthorized caller receives
403 even if these fields are invalid, while an authorized caller receives 400.
Malformed input or antiforgery can be rejected earlier with 400. An unauthenticated
caller receives 401, a missing server 404, invalid stored settings 422 and unavailable
dependencies 503. The test forum connects to production Portal and can activate production
servers. Dry Run records would-kick decisions without Siege enforcement; existing
VPN Protection continues independently.

To end an active session, send `POST
/api/integration/v1/siege-mode/servers/{gameServerId}/deactivate` with JSON
`{"sessionId":"<current session UUID>"}`, credentials and the same antiforgery
header. A successful response is 204. A stale or missing session returns 404
or 409; reload before confirming another action. Server authorization and
the actor are determined from the Portal session, not the request body.

`GET /api/integration/v1/player-links/linked-players` requires a Portal session
and returns a no-store page of the signed-in member's linked game profiles. The
profile is resolved from the authenticated Portal principal; callers cannot
select another profile. `skip` defaults to 0 and `take` to 25 (maximum 100).
Each item includes the linked-profile ID, player ID, game, username, link
method, linked/unlinked timestamps, and active state.

Player linking uses the existing Portal session for both forum origins. Fetch
`GET /api/integration/v1/session` with credentials and use its
`requestVerificationToken` in the returned `headerName` with the antiforgery
cookie on every write. Fetch a new token after login or logout. The caller's
Portal profile is resolved server-side; no forum or profile ID is accepted.

`GET /api/integration/v1/player-links/claims` returns a page of `claims` with `claimId`,
`playerId`, `username`, `gameType`, `gameServerId`, nullable `gameServerName`,
`status`, `createdAtUtc` and `expiresAtUtc`. `POST
/api/integration/v1/player-links/claim-code` returns `code`, `activatedAtUtc`
and `expiresAtUtc`. Approval codes are valid for one hour; issuance reuses an
unexpired approval code and does not revoke it. Treat the code as sensitive:
in-game commands may be visible to others, and a matching username and server
alone do not prove ownership. It creates a request, not an active link. Approve
only a request you can confidently identify as yours. The pending list contains only unexpired claims with status
`Pending`; these can be approved or declined. `skip` defaults to 0 and `take`
to 25 (maximum 100); the response includes `skip`, `take`, and `totalCount` so
callers can fetch every page. UUID fields are JSON strings.
`POST /api/integration/v1/player-links/claims/{claimId}/approve`
or `/decline` resolves a pending request, and `DELETE
/api/integration/v1/player-links/linked-players/{connectedPlayerProfileId}`
unlinks an owned record; these return 204. Claims expire after 24 hours.
All responses are no-store. A missing session returns 401, an unresolvable
identity 403 or 404, a stale/conflicting claim 409 and an unavailable
dependency 503.

During migration, previously issued legacy codes may still link immediately.
Approval codes require a compatible Server Events processor; deploy that
processor before switching Portal issuance.

The rotation download route may also show an observed-history pack when no
configured rotation exists. `/MapDownloads?game={gameType}` selects the game-wide
catalogue; it is not a server-specific collection. There is currently no public
server-collection filter.

For `GET /api/integration/v1/rotations`, check each server's `managedVariants`
as well as its `maps`: managed servers can have an empty `maps` array and
multiple playlists. Each variant contains `rotationTitle`,
`configVariableName`, `mapRotationServerAssignmentId` and ordered `maps` with
`mapName` and nullable `gameMode`. These are separate playlists, not evidence
that any particular variant is currently active.

`GET /api/integration/v1/player-map` is no-store. `points` contains one item
per eligible observation from public servers, with the individual Repository
latitude and longitude, game, activity and `count: 1`. Guests receive these
individual locations without a small-group threshold, matching the public Portal
map. `players` contains named observations at the same precision only for
authenticated callers with `Players.Read` for the corresponding game. Neither
array contains IP addresses or player identifiers.

Render map markers from `points` only and use `players` for the authorized
player ticker; drawing both arrays would duplicate observations. A live player
without valid coordinates cannot appear in either array.

The map uses online server snapshots and a sample of the latest 200 geolocated
observations requested from Repository within 48 hours, filtered to public
servers. `recentlySeen` does not mean offline: known player IDs are deduplicated
with live observations taking precedence, but unidentified rows cannot be
matched and may repeat or overlap. Counts are observations, not unique people.

For download writes, fetch `/api/integration/v1/session` with credentials and send
its `requestVerificationToken` in the returned `headerName` together with the
antiforgery cookie. The token is bound to the current session; fetch a new one
after signing in or out. ZIP creation and status use the existing authenticated
Portal identity. File grants retain the existing anonymous behavior. The versioned
download routes use the same request and response types as the
[native map download endpoints](native-map-downloads.md); capability URLs are
short-lived and must not be logged or persisted.

The aggregate statistics endpoint requires Dashboard.Read. Its 24/48-hour
figures sum Repository's per-game counts of tracked player records by last-seen
time, not distinct people. Each window uses the same UTC end time. The online
total and per-game online counts come from separate dependency snapshots.
Stats returns `503` if a required count is unavailable; it does not substitute zero.

The test OAuth provider is optional. Configure `XtremeIdiots:TestAuth:ClientId` and
`XtremeIdiots:TestAuth:ClientSecret` using the existing secure configuration system.
Its callback is `/signin-xtremeidiots-test`; production continues to use
`/signin-xtremeidiots`. Confirm the Portal host can reach the test forum's token and
user-info endpoints before enabling the provider.

A user first signs into Portal with their production forum account, then chooses
**Link test account** in their Portal profile and completes both OAuth challenges.
The test forum login is bound to the existing Portal Identity user, not to an
assumed matching numeric forum ID or email address. Unlinked test accounts cannot
sign in or create Portal profiles.

Test forum database refreshes disable OAuth clients and clear their credentials and
tokens. Register a **new client ID** after each refresh; never restore or re-enable
the previous client ID on a refreshed database. Test login links are scoped to the
issuer, client ID and subject, so a new client ID requires users to link again.
Coordinate test provider activation with the test forum workstream.
