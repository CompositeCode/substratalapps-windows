# Next ten

The next ten pieces of work for this repo, in order, as of 2026-12-17. Each one lands as its own pull request. The first three clear the pipeline so everything after them can merge on green CI. The rest finish R0's shell and build the Administration screens of R1 ([PLAN.md §5](PLAN.md#5-feature-set-by-release)).

| # | Work | Why now | Screens / files |
|---|---|---|---|
| 1 | **Regenerate the error copy from the specs.** The specs added `bff_key_limit_reached`, `bff_key_exists` and `application_not_first_party`. | The "Generated files match the specs" check fails on every PR until this lands, including #6. | `ErrorCopy.g.cs` |
| 2 | **One upstream sync for the API contract *and* the specs, whose pull requests run CI.** | Spec drift should arrive as a pull request, not as a red check on someone else's. Sync PRs sit at "action required" because the bot opened them; the sync starts CI itself through `workflow_dispatch`, which `GITHUB_TOKEN` is allowed to trigger. | `api-sync.yml` → `upstream-sync.yml` |
| 3 | **Land the draft.36 API client (#1).** Review the 33 new operations for anything the shell must handle, then merge. | Every screen after this builds on the current contract, not draft.9. | `Api/Generated`, `api/openapi.yaml` |
| 4 | **GLB-03 system states, step-up, and one error presenter.** Offline with a `/health` probe; `503` with a `Retry-After` countdown; read-only maintenance; platform announcements; the staff **Two-step required** block (`403 mfa_enrollment_required`); **Confirm it's you** step-up (`403 reauthentication_required` → `POST /auth/reauthenticate` → retry); remote client flags; and one error control with the spec's copy and the request ID, shared by every page. | Built once before twenty screens each handle errors their own way. Draft.36 made staff two-step and step-up server-enforced. | GLB-03; `SystemStatus`, `StepUpHandler`, `ErrorState`, `ErrorBar` |
| 5 | **Account security.** Turn on two-step with an authenticator app (QR code, setup key, recovery codes shown once with capture exclusion); turn it off (with step-up); see and sign out sessions. Passkeys follow separately: they need the Windows WebAuthn API. | The staff two-step block routes to ACC-05, which was still a placeholder. | ACC-04, ACC-05, ACC-06 |
| 6 | **A user, end to end.** Overview with tabs, sessions (revoke one, revoke all), suspend and reactivate, and invite or resend. | Users is the most-used admin area, and the directory already links to USR-03. | USR-02, USR-03, USR-04, USR-05 |
| 7 | **Access.** A user's access with sources, grant, turn off and back on with a 10-second Undo, "Why?", and access across users. | The core admin action (Access Control's two axes). | ACX-01 … ACX-05 |
| 8 | **Roles.** List, detail with permissions, create, and a user's role assignments. | Gates who can do everything else. | ROL-01 … ROL-04 |
| 9 | **Audit log.** Filterable log, event detail with before and after, and export. | Accountability for every change items 5–8 make. | AUD-01, AUD-02 |
| 10 | **Inbox on Windows.** Poll `unread-count` every 60 seconds, raise local Windows notifications, and badge the taskbar. | Windows has no push provider (PLATFORM-SPEC §4a); this is how alerts reach administrators. | NTF-01, NTF-02 |

## After these

- **Signed releases and auto-update** (docs/RELEASING.md). These need two decisions from you first: the signing certificate (self-signed now, or Azure Trusted Signing), and creating `downloads.substratalapps.com` in the API's AWS account.
- **R2 Developer screens:** Applications, API keys, Webhooks and Tenants.
- **Organizations admin and Send notification** (the rest of R1).
