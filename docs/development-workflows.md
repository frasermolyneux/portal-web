# Development Workflows

Target: Senior engineers working on portal-web. Covers branch strategy, CI/CD triggers, and typical development flows.

## Branch Strategy & Triggers

### Feature Development (feature/*, bugfix/*, hotfix/*)
- **build-and-test.yml**: Runs on push to feature branches
  - Separate unit, HTTP integration, and browser checks via `test-and-publish.yml`
  - No deployments
  - Purpose: Fast feedback loop for WIP changes

### Pull Requests → main
- **pr-verify.yml**: Full validation pipeline (runs on PR open, updates, reopen, and ready for review)
  - Unit and HTTP tests on every PR, including drafts; browser tests and publishing on ready PRs
  - Terraform plan for dev (skips for dependabot and copilot/* branches unless labeled)
  - Terraform plan for prd (requires `run-prd-plan` label)
  - Terraform plan+apply and app deploy to dev (requires `deploy-dev` label; skipped for draft PRs and dependabot-authored PRs)
  - Concurrency groups prevent parallel dev/prd operations
  - Copilot branches: Terraform plans skipped by default; add `run-dev-plan` label to enable

### Main Branch (on merge)
- **deploy-prd.yml**: Full promotion pipeline
  - Build → Deploy Dev → Deploy Prd
  - Uses `terraform-plan-and-apply` composite action
  - Concurrent execution prevented via workflow-level concurrency group
  - Also triggers: Weekly schedule (Thursday 3am UTC), manual dispatch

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

**Note**: This diagram shows the standard flow for `feature/*`, `bugfix/*`, and `hotfix/*` branches. For `copilot/*` branches, Terraform plans are skipped by default unless explicitly enabled with labels (see "Copilot Agent Flow" section below).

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
    I -->|Yes| J[Prd TF Plan]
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
- Dev Terraform plan runs automatically on PRs, except for copilot/* and dependabot PRs (copilot PRs can opt in via the `run-dev-plan` label)
- Prd Terraform plan requires explicit `run-prd-plan` label
- Plans use OIDC auth via environment variables from GitHub environments
- Concurrency groups (`${{ github.repository }}-dev`, `-prd`) serialize operations per environment

## Copilot Agent Flow

### Copilot Branch Behavior
- Copilot creates branches with `copilot/*` prefix
- **pr-verify.yml** special handling:
  - Terraform plans skipped by default (avoids noisy/unnecessary infra checks)
  - Add `run-dev-plan` label to PR to enable dev plan
  - Add both `run-dev-plan` and `run-prd-plan` to run both plans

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

### Typical Copilot Session Flow

```mermaid
graph TD
    A[Copilot creates copilot/* branch] --> B[Agent makes commits]
    B --> C[Agent opens PR]
    C --> D[pr-verify triggers]
    D --> E[Build & Test runs]
    E --> F{TF plans skipped by default}
    F --> G{Need infra validation?}
    G -->|Yes| H[Add run-dev-plan label]
    G -->|No| I[Review code changes]
    H --> J[Dev TF Plan runs]
    J --> K{Need prd validation?}
    K -->|Yes| L[Add run-prd-plan label]
    K -->|No| I
    L --> M[Prd TF Plan runs]
    M --> I
    I --> N[Approve & Merge]
    N --> O[Standard deploy-prd flow]
    
    style D fill:#e1f5ff
    style E fill:#e1f5ff
    style F fill:#FFE4B5
    style H fill:#ADD8E6
    style L fill:#ADD8E6
    style O fill:#ffe1e1
```

## Composite Actions (frasermolyneux/actions)

All workflows delegate to reusable composite actions from the `actions` repo:

- **dotnet-web-ci**: Build, test, publish web application
- **terraform-plan**: Init, plan, upload plan artifact
- **terraform-plan-and-apply**: Init, plan, apply in single job
- **deploy-app-service**: Deploy web app to Azure App Service

These composites use `@main` tag, so updates apply immediately across all repos.

## Quick Reference

| Scenario           | Workflow       | Trigger                  | Terraform     | Deploy  |
| ------------------ | -------------- | ------------------------ | ------------- | ------- |
| Feature commit     | build-and-test | Push to feature/*        | ❌             | ❌       |
| PR validation      | pr-verify      | PR to main               | Dev plan      | ❌       |
| Merge to main      | deploy-prd     | Push to main             | Dev+Prd apply | Dev+Prd |
| Manual dev refresh | deploy-dev     | Manual dispatch          | Dev apply     | Dev     |
| Weekly maintenance | deploy-prd     | Thursday 3am UTC         | Dev+Prd apply | Dev+Prd |
| Code quality       | codequality    | Monday 3am UTC + PR/push | ❌             | ❌       |

## Environment Secrets

OIDC authentication uses GitHub environment variables (not secrets):
- `AZURE_CLIENT_ID`: Service principal app ID
- `AZURE_TENANT_ID`: Azure AD tenant
- `AZURE_SUBSCRIPTION_ID`: Target subscription

Defined in **Development** and **Production** environments within GitHub repository settings.
