# TeamSpeak views and forum projection

Configure `Voice:ServerId` with the repository voice server GUID through the existing
application configuration mechanism. In Azure App Configuration, store
`XtremeIdiots.Portal.Web:Voice:ServerId` under the matching
`AzureAppConfiguration:Environment` label (falling back to the application's
environment name). The provider selects and trims that namespace; a bare stored
`Voice:ServerId` key is not selected. Update `Sentinel` under the same label and
allow request-driven refresh after its five-minute refresh interval, or restart
the application. Verify navigation and the projection after activation.
The GUID identifies a repository server record with `GameType.TeamSpeak3`.
Record creation and activation are separately owned and must wait until every
inventory consumer supports that type. The web application resolves Repository
client and abstractions v6.0.8; v6.0.4 cannot decode the `TeamSpeak3` enum value.
Without configuration navigation hides the feature and a direct
Portal visit reports unknown status; the
integration endpoint returns 503. No synthetic production roster is provided.

`/Voice` shows all observed channels and public nicknames, including empty,
spacer and password-protected channels. Country flags use collector-provided
country data and local assets, never client IP lookups. Unknown means no current
trustworthy complete observation is available; `observedUtc` may still identify a
historical complete observation. Only Unknown with a null `observedUtc` means
never completely observed. The repository withholds the public tree whenever
the state is not Online;
the elevated tree is explicitly last observed, not live.
Dependency failures return 503, not an empty-online response. Refresh is a normal
GET; no mutations or identity linking are implemented.

`/Voice/Admin` and `/Voice/Profile/{id}?skip=0` require `Voice.Read`: authenticated
Webmaster, Senior Admin or Head Admin of any game. The elevated tree includes
channel metadata and member profile links. Sessions are paginated in groups of
20 and labelled as observational/inferred; an unclosed session is not proof of
current presence. A voice identity is not a verified Portal or player identity.

## Mixed server inventories

TeamSpeak records are excluded from ordinary game-server lists, banners, forum
game feeds, game analytics, map rotations and game-agent dashboards, regardless
of public-list or agent flags. Filtered repository queries preserve game-only
paging and counts. Missing game-count evidence is unavailable, not zero.

Generic `GameServers` administration retains TeamSpeak records for metadata,
credentials and normal management. Its game-admin detail link redirects to
generic server details rather than presenting game-player status. Game RCON,
map operations and Siege Mode reject voice servers before invoking game
integrations; dedicated voice views remain read-only.

## portal-invision contract

GET `/api/integration/v1/voice` anonymously, using the existing `ForumIntegration`
CORS origin allowlist. The response is the v6.0.8 `VoicePublicSnapshotDto`, with
camelCase JSON names:

- `schemaVersion`, `serverId`, `revision`, `observedUtc`, `state`
- `channels`: `channelId`, `parentChannelId`, `order`, `name`, `isSpacer`,
  `passwordProtected`
- `members`: `channelId`, `order`, `nickname`, `countryCode`, `countryName`

`state` is a string: `Unknown`, `Online`, `Stale`, or `Offline`. Use `observedUtc`
as the observation timestamp; display no connected/zero-user claim for Unknown
or 503. Unknown/Stale/Offline responses contain no public channels or members. Preserve all channels and sibling
order, associate members by channelId, and render names as text, never HTML.
Do not cache responses: both public and elevated routes send no-store.
No identity/profile links, IPs, unique identifiers, groups, topics, descriptions
or credentials are exposed to forum consumers. There is no public sessions API.
