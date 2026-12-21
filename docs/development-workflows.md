# Development Workflows

Target: Senior engineers working on portal-web. Covers branch strategy, CI/CD triggers, and typical development flows.

## Branch Strategy & Triggers

### Feature Development (feature/*, bugfix/*, hotfix/*)
- **build-and-test.yml**: Runs on push to feature branches
  - Matching source changes use `feature-tests` for separate unit, HTTP integration, and browser checks via `test-and-publish.yml`
  - Terraform changes request a Dev plan
  - No deployments
  - Purpose: Fast feedback loop for WIP changes

### Pull request events

**PR Verify** (`pr-verify.yml`) treats `opened`, `synchronize`, `reopened` and
`ready_for_review` as source events, including on `copilot/*` branches. Only
full non-draft source runs own the required `build-and-test` aggregate. Source
runs also own the [PR test comment](ui-testing.md#github-actions-and-pull-requests).
**PR Controls** (`pr-controls.yml`) handles label additions in a separate
workflow and calls PR Verify only for the requested operation.

| Event | Tests and publishing | Terraform and deployment |
| --- | --- | --- |
| Draft source | Unit and HTTP only (`Draft test gate`) | None |
| Non-draft source | Unit, HTTP, Browser and publish | After success, Dev plan by default. With `deploy-dev`, Dev apply and app deployment instead (no Dev write for Dependabot authors). With `run-prd-plan`, also plan Prd. |
| Add `run-prd-plan` to a non-draft | Verify existing source validation only | Prd plan only after verification; never apply |
| Add `deploy-dev` to a non-draft not authored by Dependabot | Fresh full suites and publish (`Dev artifact gate`) | Dev apply and app deployment using this run's artifact only |
| Other label additions, including controls on drafts or ineligible Dev requests | No jobs run | None |
| Remove a label | No workflow triggered | None |

Wait for non-draft validation before adding `run-prd-plan`. The PR Verify run
title records the PR number, source event and tested merge SHA. The verification
job has only `actions: read`, no checkout and no cloud access. It waits up to
30 minutes for the latest source attempt for the same repository, PR, head
and tested merge. That attempt must have a successful `build-and-test`; an
older success, a draft gate or a skipped job does not qualify. If the request
times out, remove and re-add the label after validation succeeds. A later
source update honours labels still present; adding one label
does not retrigger the other. Removing a label does not cancel work in progress.

Once the Production slot is available, both source and label plans recheck that
the PR is open, non-draft, still labelled `run-prd-plan` and on the same head
and merge commit. An unreadable or changed request stops before Terraform.
For a label plan, **re-run all PR Controls jobs** rather than retrying the plan
alone. A partial retry can retain an old verifier output, so the plan rejects
a missing or earlier attempt number.

### Main Branch (on merge)
- **deploy-prd.yml**: Promotion pipeline only for matching workload paths; PR Verify and documentation changes alone do not trigger deployment
  - Build → Deploy Dev → Deploy Prd
  - Uses `terraform-plan-and-apply` composite action
  - Concurrent execution prevented via workflow-level concurrency group
  - Also triggers: Weekly schedule (Wednesday 09:00 UTC), manual dispatch

### Scheduled & On-Demand
- **codequality.yml**: Weekly Monday 3am UTC + on PR/push to main
  - SonarCloud analysis
- **deploy-dev.yml**: Manual dispatch only
  - Fast path to refresh dev environment without merging to main
- **copilot-setup-steps.yml**: Validates agent setup on workflow changes

## Standard Developer Flow

### Local Development

On a fresh checkout, run `pwsh -NoProfile -File scripts/setup-test-environment.ps1`
before the normal edit/test loop. The [UI testing guide](ui-testing.md) documents
the shared bootstrap, supported runtimes, and Linux browser dependencies.

```bash
# Standard validation sequence (from dotnet-commands.instructions.md)
dotnet clean src/XtremeIdiots.Portal.Web/XtremeIdiots.Portal.Web.csproj
dotnet build src/XtremeIdiots.Portal.Web/XtremeIdiots.Portal.Web.csproj
pwsh -NoProfile -File scripts/run-tests.ps1 -Suite Unit
pwsh -NoProfile -File scripts/run-tests.ps1 -Suite HttpIntegration
```

Dashboard and Server analytics widget behavior can be checked without a browser:

```pwsh
node --test scripts/analytics-widgets.test.js
```

These widgets use the Repository SDK's nullable `RecordedActivity` buckets, never
legacy latest-presence trends as historical activity. Older API hosts without
that field display unavailable history. Deploy the compatible Repository API and
SDK before the Web update. Recorded players have a session that starts in or
overlaps the clipped UTC bucket, including starts with zero observed duration;
session starts occur within it, and observed session-interval player-hours use
clipped duration through the last confirmation, including intervals between
confirmations and unknown-map time. They are not profile measured map-segment
playtime, server uptime, or average session length. Known bots are excluded, but unclassified
sessions remain. Neither returned buckets nor status samples prove complete
coverage. Status-sample map averages/peaks/shares are not map plays or elapsed time.
The host currently reports `RecordedActivityCoverage` as `unknown`; missing or
unrecognized values must not be interpreted as complete coverage.
The Dashboard requests `includeComposition=false` to avoid unused rankings;
the Repository API defaults that option to true for existing callers.
The admin server embed loads history on tab activation and event/chat/map
summaries only when expanded.

### API cancellation and unavailable reads

The API error wrapper propagates `OperationCanceledException` when
`HttpContext.RequestAborted` is canceled, leaving disconnect handling to ASP.NET
Core rather than manufacturing a 500 and recording an application error.
Cancellation without a request abort still follows the existing error path;
`TaskCanceledException` alone is not evidence of a client disconnect or a
specific dependency timeout.

The Siege banner authorizes each server before issuing sequential, bounded
Repository current-session batches (up to 1,000 IDs); an empty scope makes no
session request. Results are fetched on every poll, and missing sessions mean
inactive, while failed or invalid batch responses return 503. Deploy the
compatible Repository API before the Web consumer.

Unread-notification counts and server-banner configuration reads return 503 when
required data is unavailable, rather than a zero count or a partial banner list.
An existing server configuration with no HTML banner remains a valid omission.
When comparing release telemetry, separate request-abort 499s from genuine
dependency failures and compare equivalent routes and observation windows.

### Feature Branch → PR → Merge Flow

This example follows a non-draft PR with application changes and no Dev deployment request.

```mermaid
graph TD
    A[Create feature branch] --> B[Make commits]
    B --> C{Push to feature/*}
    C --> D[build-and-test runs]
    D --> E[Open PR to main]
    E --> F[pr-verify triggers]
    F --> G[Build & Test]
    G --> H[Dev TF Plan]
    H --> I{Add run-prd-plan label?}
    I -->|Yes| V[Verify current source validation]
    V -->|Success| J[Prd TF Plan]
    I -->|No| K[Review & Approve]
    J --> K
    K --> L[Merge PR]
    L --> M[deploy-prd triggers]
    M --> N[Build & Test]
    N --> O[Dev TF Apply]
    O --> P[Deploy to Dev]
    P --> Q[Prd TF Apply]
    Q --> R[Deploy to Prd]
    
    style D fill:#e1f5ff
    style F fill:#e1f5ff
    style M fill:#ffe1e1
    style O fill:#90EE90
    style P fill:#90EE90
    style Q fill:#FFB6C1
    style R fill:#FFB6C1
```

### Infrastructure Changes
- Plans use OIDC auth via environment variables from GitHub environments
- Concurrency groups (`${{ github.repository }}-dev`, `-prd`) serialize operations per environment
- Label runs have separate workflow concurrency keys so they cannot replace a queued source run. New source runs do not cancel running operations. PR Verify queues environment jobs (`queue: max`) instead of replacing pending work.

## Copilot Agent Flow

### Agent Setup
- **copilot-setup-steps.yml** defines pre-requisites
  - Checks out code and resolves .NET from `global.json` and Node.js from `.node-version`
  - Runs the shared dependency bootstrap, builds Release, installs Chromium with Linux dependencies, and runs one browser smoke test
  - Runs automatically when setup scripts, runtime versions, or dependency manifests change
  - Manual dispatch available for testing
  - A failed setup is not a ready environment: inspect the failing step and bootstrap TRX before running more tests

The devcontainer installs the same SDK and Node.js line and runs the full bootstrap
on creation. CI uses separate Unit, HTTP integration, and Browser jobs, each
building its own selected project on an isolated runner. Only the browser job
installs Chromium. A test gate requires every mandatory suite to pass before
publishing; deployable artifact names, build-version output, deployment conditions,
and seven-day test-result retention remain in place. Draft PRs run Unit and HTTP
only and cannot publish or deploy.

## Composite Actions (frasermolyneux/actions)

The local `test-and-publish.yml` workflow owns testing and publishing. Shared
actions are pinned by full commit SHA; [verify each exact patch tag](https://github.com/frasermolyneux/actions/blob/main/docs/action-versioning.md#verifying-a-pin)
before changing a pin.

- **verify-pr-validation**: Check existing source validation for a production plan request
- **terraform-plan**: Init, plan, store saved plan
- **terraform-plan-and-apply**: Init, plan, apply in single job
- **deploy-app-service**: Deploy web app to Azure App Service

## Quick Reference

| Scenario           | Workflow       | Trigger                  | Terraform     | Deploy  |
| ------------------ | -------------- | ------------------------ | ------------- | ------- |
| Feature commit     | build-and-test | Push to feature/*        | Dev plan for Terraform changes | ❌ |
| PR validation      | pr-verify / pr-controls | [PR event matrix](#pull-request-events) | Depends on event | Dev only by request |
| Merge to main      | deploy-prd     | Matching workload paths  | As needed     | As needed |
| Manual dev refresh | deploy-dev     | Manual dispatch          | Dev apply     | Dev     |
| Weekly maintenance | deploy-prd     | Wednesday 09:00 UTC      | Prd as needed | As needed |
| Code quality       | codequality    | Monday 3am UTC + PR/push | ❌             | ❌       |

## Environment Secrets

OIDC authentication uses GitHub environment variables (not secrets):
- `AZURE_CLIENT_ID`: Service principal app ID
- `AZURE_TENANT_ID`: Azure AD tenant
- `AZURE_SUBSCRIPTION_ID`: Target subscription

Defined in **Development** and **Production** environments within GitHub repository settings.
