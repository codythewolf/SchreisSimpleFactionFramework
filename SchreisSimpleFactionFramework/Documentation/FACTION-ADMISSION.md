# Faction admission policies

Direct player admission supports invitation-only, open and application-based modes. Each faction stores its policy. Only its Leader or a server administrator may change it. Faction types supply defaults for new factions through `AdmissionDefaults`; changing those defaults leaves existing factions' policies unchanged.

| Setting | Default | Meaning |
|---|---|---|
| `Mode` | `InvitationOnly` | `InvitationOnly`, `Open` or `Application`. |
| `ApplicationLifetimeMinutes` | 10080 | Seven real days. Valid range 1–5256000 minutes. |
| `KickBlockMinutes` | 1440 | 24 real hours. Valid range 0–5256000 minutes; zero disables new kick restrictions. |

Durations use elapsed UTC time, including offline time and server downtime. Existing applications and restrictions keep the expiry assigned when created. The mode is stored as a readable enum name in JSON; integer enum values are also accepted. Existing records without admission fields receive invitation-only, seven-day application and 24-hour kick defaults.

## Admission routes

An authorized invitation remains valid in every mode and requires the recipient's acceptance. Open joining allows the player to join directly. Application mode requires the player to apply and an authorized reviewer to approve the request. Approval completes admission and supports offline applicants.

All three routes use the same membership commit path. It checks the current faction/type availability, membership conflicts, capacity and admission restrictions. The configured entry rank, permanent recognition of full descendant members, uninterrupted-membership timestamp, automatic-promotion checks, membership taxation, audit and native-group synchronization retain their existing rules. Applications and invitations do not reserve member slots. Application submission also requires current membership eligibility.

Pending applicants receive no membership, chat or inherited benefits. Each faction retains the latest application per player, identified by a stable application ID. The review list displays the player name, an `app-` alias and the full ID. Reviewers can use any of these references for a pending application. Earlier requests remain in the faction's audit history. Statuses are pending, accepted, rejected, withdrawn, cancelled or expired. Expiry is evaluated against the submitted deadline. Applicants may inspect or withdraw their own pending request. Reviewers may reject with a reason. A new request can replace a resolved or expired request.

Switching away from application mode cancels current pending applications with a recorded reason. It does not admit anyone. Successful direct admission through any route resolves that player's pending application as accepted. An explicit admission block cancels their pending application. Applications submitted before a lifetime edit retain their original deadline.

## Permissions

Leaders and server administrators retain full authority. Other ranks require explicitly assigned grants:

| Permission | Capability |
|---|---|
| `ViewApplications` | List pending applications. |
| `ApproveApplications` | Approve a current application after admission checks. |
| `RejectApplications` | Reject a current application. |
| `BlockAdmissions` | Place an explicit admission block on a known player. |
| `UnblockAdmissions` | Clear selected explicit or kick restrictions. |

`manageApplications` expands to the three application permissions. `manageAdmissionBlocks` expands to the two block permissions. These new bundles require explicit assignment. Existing bundles, including `manageMembers`, keep their original members. Officer defaults are unchanged. Policy configuration is exclusive to Leaders/server administrators and has no delegable rank permission.

For current direct members, delegated blocking and unblocking require the target's rank to be strictly below the actor's. Delegated actors cannot manage their own restrictions. Known nonmembers have no direct rank to compare. Server administrators and the faction Leader retain supreme management authority. Read-only inspection is available during recovery under its normal visibility rules; policy, application and block changes are blocked during pending removal or ownership/membership recovery.

## Explicit blocks and kick restrictions

`block` prevents future direct joining, application submission, invitation acceptance and ordinary automatic parent-membership grants. It leaves existing memberships and inherited benefits intact. An explicit block remains until cleared.

A successful `kick` also applies that faction's configured temporary restriction. `kickdown` uses each affected faction's own duration wherever a direct membership is removed. Membership removal and restriction are saved together. A verified rejected save leaves both unchanged; an uncertain persistence outcome requires the existing register-recovery process. A new kick cannot shorten an existing kick restriction. Zero prevents a new restriction and does not clear a previously issued one. Expiry restores eligibility only; the former member must obtain membership again under the current policy and entry rank.

Explicit and kick restrictions coexist. Clearing one leaves the other effective. `unblock` defaults to clearing both, with `manual` and `kick` selectors available.

## Hierarchy and compulsory Mutiny

Admission modes govern ordinary player-initiated routes. Existing parent approvals still authorize structural child founding/admission and required child-leader standing. Admission blocks apply whenever those actions create a new direct membership, including server-admin-issued ordinary leadership changes. Existing direct membership or a rank increase alone is unaffected.

Compulsory Mutiny has a narrow exception for forced ownership transfers and their required parent memberships. The verified secession operation supplies a scoped list of compelled memberships to the faction-register guard. Active overridden restrictions remain in place. The affected faction records the player, separating faction, UTC timestamp and exception reason; the global faction audit preserves the change. Historical exception evidence cannot authorize later ordinary admissions. Previews disclose the exceptions and confirmations revalidate the current plan.

## Commands

Quote each name or reason containing spaces. Admission commands accept a faction's name or stable ID. Player references accept known server UIDs or last recorded names. Application review accepts an application ID or player reference.

| Command | Function |
|---|---|
| `/faction admission <faction> [info]` | Show the policy. |
| `/faction admission <faction> mode invite\|open\|application` | Set the admission mode. |
| `/faction admission <faction> applicationlifetime <minutes>` | Set the lifetime for future applications. |
| `/faction admission <faction> kickblock <minutes>` | Set the duration for future kick restrictions; zero disables them. |
| `/faction join <faction>` | Join an open faction. |
| `/faction apply <faction>` | Submit a membership application. |
| `/faction application <faction> [status]` | Inspect your latest request, including its outcome. |
| `/faction application <faction> withdraw` | Withdraw your pending request. |
| `/faction application <faction> list [page]` | List pending requests, ten per page. |
| `/faction application <faction> approve <playerOrApplicationAliasOrId>` | Approve a current request and complete admission. |
| `/faction application <faction> reject <playerOrApplicationAliasOrId> [reason]` | Reject a current request. |
| `/faction block <faction> <player> [reason]` | Place an explicit block. |
| `/faction unblock <faction> <player> [all\|manual\|kick]` | Clear selected restrictions. |
| `/faction blocks <faction> [page]` | Inspect active restrictions, ten per page. |

Existing `/faction invite`, `accept`, `kick` and `kickdown` commands keep their argument order. Their admission checks and kick consequences follow the rules above. Application outcomes are available through the applicant's status command; incoming requests are listed for authorized reviewers.

Server administrators can configure founding defaults with `/factiontype set <type> AdmissionMode invite|open|application`, `ApplicationLifetimeMinutes <minutes>` and `KickBlockMinutes <minutes>`. The faction-type inspection command shows those defaults. For example:

```text
/faction admission "My Faction" mode application
/faction rank "My Faction" permission officer manageApplications true
/faction apply "My Faction"
/faction application "My Faction" list
/faction application "My Faction" approve PlayerName
/faction admission "My Faction" kickblock 0
```

The public schema 1 faction register stores admission settings, applications and blocks. No new currency movement or admission fee is introduced. Native groups remain projections; their native join-policy command cannot bypass faction admission.

## Verification

The Release solution builds with zero warnings and errors. Admission and affected-system reports cover 83 distinct cases with passing latest outcomes. The final selections pass 16/16, 2/2, 2/2 and 4/4. New tests cover defaults, expiry boundaries, persistence, all admission routes, current permissions/capacity, mandatory hierarchy standing, the limited Mutiny exception, recovery restrictions and failed-write rollback. Both stages of `AdmissionRestartScenarios` pass, including exact saved deadlines, offline approval and type defaults. See [the feature status](FEATURE_STATUS.md#admission-policies-2026-11-19) for report names and scope. This is targeted server/Atlas verification, not a full-suite or human-client acceptance claim.
