# ModCore v2 → v3 parity and upgrade plan

Source audit: 2026-12-22. Local `master` at `88b3ac8`, local `next/master` at `bf7c4b5`. The feature audit was read from source only: no service was run and no remote was refreshed. The migrator was later fixed and run against synthetic v2 data (section 1).

## How to use this document

V2 is the behavior reference, not code to port. Build on v3's REST client, localization, interaction framework, and message builders. Server configuration belongs in the web app launched inside Discord.

Two database rules:

1. **Migrated v2 data must keep working.** Same level curve, same tag resolution, same pending reminders and unbans.
2. **Schema changes are additive and agreed first.** New columns and tables are marked **[schema]**. Nothing here has been applied. Do not renumber stored enum values (`TimerTypes`, `InfractionType`, `EmbedMessageLinks`).

Status words:

- **Present**: implementation found; not tested parity.
- **Partial**: implementation exists but behavior is missing.
- **Missing**: nothing found in Consumer, Jobs, or the embedded Dashboard.

Paths: v2 paths are on `master` under `ModCore/`. V3 paths are under `src/`.

Contents: [Summary](#summary) · [Fix the migrator first](#1-fix-the-migrator-first) · [Data map](#2-where-v2-data-lives-in-v3) · [Foundations](#3-shared-foundations) · [Infractions](#4-infraction-system) · [Features](#5-features) · [Schema proposals](#6-schema-proposals) · [Order](#7-suggested-order) · [Decisions](#8-decisions-needed)

## Summary

| Area | Present | Partial | Missing |
| --- | --- | --- | --- |
| Slash commands (48) | 2 (`/about`, `/coinflip`) | 2 (`/hackban`, `/remind me`) | 44 |
| Context menus (4) | 0 | 0 | 4 |
| Event-driven behavior | 0 | 1 (reminder delivery) | the rest |
| Embedded settings pages | 0 | 0 | all placeholders |

## 1. Fix the migrator first

The migrator fixes are done, tested on 2026-12-22 with a small synthetic v2 database on PostgreSQL 16. **Still to do before real data:** a trial run on a copy of the v2 database.

It could not run at all before these:

| Done | Defect | Fix |
| --- | --- | --- |
| [x] | `ModCore.Common.Database` compiled its migrations against EF Core Relational 10.0.9, but the projects using it loaded 10.0.4. EF found no migrations and created no tables. This also affected the Shard service. | Explicit 10.0.9 package reference. |
| [x] | The model marked `mcore_timers.data` required while the migrations made it nullable, so EF refused to migrate. | Model now matches the column. No schema change. |
| [x] | `UnbanTimerData.DisplayName` carried a number-handling attribute, so any pending tempban crashed the run. | Attribute removed. |
| [x] | A repeated autorole ID, or a null `role_ids` list, crashed the run. | Both tolerated. |

Data defects:

| Done | Severity | Defect | Fix |
| --- | --- | --- | --- |
| [x] | High | V2 server-wide tags (`ChannelId = -1`) landed on a channel that does not exist. | `ChannelId < 1` becomes `null`. |
| [x] | High | Tags were deduplicated by name, ignoring channel, so overrides were lost. | Deduplicate on guild, channel, and name. |
| [x] | High | Stars from all servers attached to the first server's starboard. | Looked up per guild. |
| [x] | High | A guild with stars and no starboard aborted the run. | It gets a disabled starboard that keeps the history. |
| [x] | Medium | `{{image:…}}` and `{{embed-title:…}}` stayed in the welcome message as text. | Removed from the text. Plain-text messages get the image link appended, as v2 did. |
| [x] | Medium | A configured but disabled welcome message was lost. | Always copied, with the enabled flag. Nickname approval is still copied only when enabled: v3 has no flag, and a set channel turns it on. |
| [x] | Medium | `ModLog_Enable` was not mapped. | If enabled, `ModlogChannelId` is the v2 log channel. |
| [x] | Medium | Running the tool twice duplicated reminders. | It refuses a target that already holds guilds, users, or timers. The whole run is one transaction, so a failed run can simply be repeated. |
| [x] | Low | Unset channels were written as `0` or `null`. | `null`. The welcome and level channel columns are not nullable and keep `0`. |
| [x] | Low | `LogRoleEdits` was set from the v2 role toggle, which only covered assignment. | `false`. |

The migration needs an empty target, so run it before any service touches the new database.

Also plan for: pending timers whose time has passed will all fire when Jobs first starts.

### Not migrated

| V2 data | Migrator stance | Proposal |
| --- | --- | --- |
| Link filter and exemptions | Skipped on purpose ("will differ too much") | Redesign as automod (section 5). **[schema]** |
| Reaction roles and self-roles | Skipped on purpose (deprecated, replaced by role menus) | Do not port. |
| Role-state ignored roles and channels | No v3 column | **[schema]** ignore table, or confirm the lists are unused. |
| Starboard `allow_nsfw` | No v3 column | Keep v2's effective rule (NSFW messages only into NSFW boards). |
| Reminder message ID and snooze context | Dropped | Migrated reminders lose "Jump to context". Add optional fields to the reminder JSON. |
| Command ID and database info tables | Not needed | None. |
| Warnings, bans, mod notes | V2 had already removed these tables | Infraction history starts empty (section 4). |

## 2. Where v2 data lives in v3

V2 kept one JSON blob per guild (`mcore_guild_config.settings`). V3 is relational under `ModCore.Common.Database/Entities/`.

| V2 setting or table | V3 home | Migrated |
| --- | --- | --- |
| `actionlog` toggles and channel | `DatabaseLoggerSettings` | Yes |
| `autorole` | `DatabaseGuild.AutoRoleEnabled`, `DatabaseAutoRole` | Yes |
| `role_state` | `DatabaseGuild.PersistUserRoles` / `Overrides` / `Nicknames` | Toggles only |
| `Starboard` | `DatabaseStarboard` (several per guild; emoji as `name` or `name:id`) | Yes, if a channel is set |
| `welcome` | `DatabaseWelcomeSettings.WelcomeMessageJson` (a `CreateMessage`) | Enabled only |
| `nicknameconfirm` | `DatabaseGuild.NicknameConfirmationChannelId` (set means enabled) | Enabled only |
| `levels` | `DatabaseLevelSettings` | Yes |
| `role_menus` | `DatabaseRoleMenu`, `DatabaseRoleMenuRole` | Yes |
| `EmbedMessageLinks` | `DatabaseGuild.EmbedMessageLinks` (same values) | Yes |
| `mcore_levels` | `DatabaseLevelData` | Yes |
| `mcore_stars` | `DatabaseStarboardItem` (one row per star) | Yes, see defects |
| `mcore_tags` | `DatabaseTag`, `DatabaseTagHistory` | Yes, see defects |
| `mcore_rolestate_*` | `DatabaseRoleState`, `DatabaseOverrideState`, `DatabaseNicknameState` | Yes |
| `mcore_timers` | `DatabaseTimer` (encrypted JSON) | Reminders and unbans |

## 3. Shared foundations

These block several features each. Build them before the features that need them.

| Done | Foundation | Today | Needed |
| --- | --- | --- | --- |
| [ ] | Gateway events | `GatewayIngest` publishes only `InteractionCreate`. | Publish message, reaction, member, invite, ban, channel, and guild events, and add Consumer subscribers. |
| [ ] | Buttons, selects, modals, autocomplete | Consumer routes by command name only. | Route by interaction type and `custom_id`, with a permission check on every handler. |
| [ ] | State that survives restarts | V2 held polls, raffles, and snipes in process memory. | Redis for short-lived state, the database for anything with a deadline. |
| [ ] | Timer dispatch | Jobs handles `Reminder` only and removes unknown types. | Add `Unban` and new types before migrated timers run. |
| [ ] | Row creation | `TouchGuild` exists; there is no user equivalent. | `TouchUser`, since level, star, tag, and state rows reference `DatabaseUser`. |
| [ ] | Command failures | A thrown exception (for example an unreadable time) leaves no reply. | A common handler that sends a localized ephemeral error. |
| [ ] | Permissions | Commands set default permissions only. | Shared checks for bot permissions and role hierarchy before any action. |
| [ ] | Settings API | The embedded server only exchanges the OAuth token. | Authenticated read and write endpoints with a per-guild `Manage Server` check and cache invalidation. |
| [ ] | Command registration | Consumer bulk-overwrites global commands on a hardcoded app ID and deletes the `launch` entry point. | Read the app ID from configuration and register a `/config` or entry point. |

## 4. Infraction system

This is the main thing v3 adds on top of v2. V2 moderation left only an optional log message; v3 can give every action a searchable record.

### What exists

- `DatabaseInfraction`: ID, guild, user, moderator, reason, notified flag, and type. Types already cover warning, ban, kick, mute, tempban, softban, hackban, massban, isolate, appealed, appeal denied, and voice ban.
- `InfractionHelper` for create and list.
- `/warn` and `/infractions` in the older Shard service, a Consumer `/ban` that records one, a read-only web page, and `DatabaseBanAppeal`.

### Problems to fix before building on it

| Done | Problem |
| --- | --- |
| [ ] | `BanCommand` passes the **target's** ID as the responsible moderator. |
| [ ] | `BanCommand` has the ban call commented out, yet DMs the user, reports success, and records a ban. |
| [ ] | The reason is stored already wrapped in a code block. Store plain text and format on display. |
| [ ] | `/warn` records `user_was_notified = true` but sends no DM. |
| [ ] | No timestamp, so history cannot be ordered by date, expired, or shown with a time. |

### Design

**One moderation service.** Every command, automod rule, and timer goes through it:

1. Check the moderator's permission, the bot's permission, and role hierarchy. Refuse self and owner targets.
2. DM the user if requested (before bans and kicks, while a shared server still exists).
3. Perform the Discord action and check the result. On failure, record nothing and say so.
4. Write the infraction.
5. Post to the mod log if `ModlogChannelId` is set.
6. Reply with the case number.

**Record changes [schema]**, all nullable or defaulted so existing rows stay valid: `created_at`, `case_number` (per guild), `expires_at`, `revoked_at`, `revoked_by`, `revoke_reason`, `source` (command, automod, audit log), `evidence_url`.

**Types.** Keep existing values. Use `Mute` for Discord timeouts. Append new values such as `Unban` at the end. Prefer `revoked_at` for reversals over new "undo" types.

**Commands.** `/warn`, `/infractions` (paginated, filter by type and active), `/case view`, `/case edit-reason`, `/case revoke`, `/unban`, `/timeout`, `/kick`. The last three are new, not parity. Add a "View infractions" user context menu.

**Automation (later).** Optional per-guild escalation, for example three active warnings lead to a timeout. **[schema]** Record bans made outside the bot from the audit log with `source = audit log`.

**Appeals.** Link `DatabaseBanAppeal` to the ban's case; approving unbans and sets `revoked_at`.

**Importing old bans.** V2 has no history to import. An opt-in import of the server's current ban list is possible, but it has no moderator or date; mark those rows as imported.

**Privacy.** Reasons are stored in plain text. `[EncryptedColumn]` can be added later because decryption passes legacy plain text through; use guild and user ID as context, since the row ID is generated. Decide how long records are kept and include them in data export and deletion.

## 5. Features

Each entry gives the v2 behavior to keep, the v3 upgrade, and its data. All are Missing unless noted.

### 5.1 General commands

| Done | Feature | Keep from v2 | Upgrade for v3 | Data |
| --- | --- | --- | --- | --- |
| [x] | `/about` (**Present**) | Credits and links | Add a fallback when fetching the bot user fails; show the build version. | None |
| [x] | `/coinflip` (**Present**) | Animation and result | None required. | None |
| [ ] | `/avatar` | User's avatar with link | Server and global avatar, format links, Components V2 media gallery, user context menu. | None |
| [ ] | `/status` | Ping, guild and shard counts, uptime, OS, framework | Services report a heartbeat to Redis so the command shows every shard and service. | Cache |
| [ ] | `/command` + autocomplete | Posts a command mention | Fill autocomplete from the registered command list, including subcommands. | Cache |
| [ ] | `/translate`, message "Translate (DeepL)" | Auto-detect source, default `en-US`, language autocomplete | One service for both. Default to the user's locale, make replies ephemeral with a "share" button, limit usage per user, allow no mentions in output. | None |
| [ ] | `/contact` and owner reply | Category, then modal; owner replies by button and the user gets a DM | Modal with a category select. Owner channel in configuration. Carry a reply ID in `custom_id`; rate limit. | Optional feedback table **[schema]** |
| [ ] | `/nick` and approval | 1–32 characters; auto-apply for users with Change Nickname; otherwise approve or deny buttons (Manage Nicknames) with a DM outcome | Re-check permission on click, record who decided, expire old requests, suppress mentions. | `NicknameConfirmationChannelId` |
| [ ] | Show Pronouns | User context menu through PronounDB | Verify the current PronounDB API; cache results. | Cache |
| [ ] | Copy emoji, Copy sticker | Copy from a message into this server | Picker when a message has several; check the bot permission and free slots; keep the name editable. | None |

### 5.2 Info commands

| Done | Feature | Upgrade for v3 |
| --- | --- | --- |
| [ ] | `/info member` | Roles, join and account dates, and, for moderators only, active infraction count with a button to the list. |
| [ ] | `/info permissions`, `channel-permissions` | Group by category and show which role or overwrite grants each one. |
| [ ] | `/info role`, `server`, `channel` | Components V2 layout. Keep v2's permission and visibility checks. |

No stored data is needed beyond infractions.

### 5.3 Moderation

All ban-type commands go through the service in section 4 and record a case.

| Done | Feature | Keep from v2 | Upgrade for v3 | Record |
| --- | --- | --- | --- | --- |
| [ ] | `/hackban` (**Partial**) | Ban by ID, reason, 7 days of messages removed | Check the REST result; restore `reason`; choose message deletion window. It currently deletes 0 days. | `HackBan` |
| [ ] | `/tempban` | Duration text, DM with rejoin time, 7 days removed, unban timer | Allow users no longer in the server; validate duration; one active unban timer per user; link timer to case. | `TempBan`, `expires_at` |
| [ ] | `/softban` | DM, ban, unban | Report a failed unban clearly, since the user stays banned. | `SoftBan` |
| [ ] | `/massban` | Modal of comma-separated IDs, reports failures | Also accept newlines and spaces, deduplicate, show a preview to confirm, respect rate limits, use Discord's bulk ban endpoint. | One `MassBan` per user |
| [ ] | `/isolate` | Private thread with up to 5 users, reason, moderator added | Add a "close and archive" button; check each user can see the channel (v2 assumed they were members). | `Isolate` |
| [ ] | `/offtopic` | Copies up to 25 recent messages to another channel by webhook | Keep attachments, block all mentions in copies, validate the limit, delete the webhook even on failure, select messages from a context menu. | None |

### 5.4 Purge

`/purge regular`, `user`, `regex`, `bots`, `attachments`, `images`. Keep: limit 1–100 (default 50), skip 0–99, nothing older than 14 days, Manage Messages.

| Done | Upgrade |
| --- | --- |
| [ ] | One filter pipeline shared by all six subcommands. |
| [ ] | Run regex with a match timeout, so a bad pattern cannot stall the service. |
| [ ] | Defer the reply, preview the count with a confirm button for large purges, and handle a single message (bulk delete needs two). |
| [ ] | Post one mod log entry with moderator, channel, filter, count, and an optional transcript. |

### 5.5 Reminders

| Done | Feature | Keep from v2 | Upgrade for v3 |
| --- | --- | --- | --- |
| [ ] | `/remind me` (**Partial**) | Text up to 128 characters, 15 seconds to 1 year | Restore those checks, handle unreadable times, localize, replace the copied v2 `DateHelper`, store time zone preference later. |
| [ ] | Delivery (**Partial**) | Mention, relative time, jump link, snooze button | DM fallback when the channel or membership is gone; keep a failed reminder for retry instead of removing it. |
| [ ] | `/remind list` | Own reminders, 5 per page | Ephemeral, with cancel buttons. |
| [ ] | `/remind stop` + autocomplete, `clear` | Own reminders only; confirm before clearing | Publish a reschedule event after deleting. |
| [ ] | Snooze | Button and modal for a new time | Preset durations plus custom; only the owner may use it. |
| [ ] | Recurring reminders (new) | — | Add an interval field to the reminder JSON; needs no column. |

Data: `DatabaseTimer` with `ReminderTimerData`. Timer data is encrypted with guild and shard ID as context, so never change those on an existing row. V2 had no per-user limit on reminders; add one.

### 5.6 Levels

| Done | Feature | Upgrade for v3 |
| --- | --- | --- |
| [ ] | XP accrual and level-up message | Consume message events; keep the cooldown in Redis; update with one atomic statement. |
| [ ] | `/level info`, `/level leaderboard` | Progress bar, own rank, paginated leaderboard. |
| [ ] | Role rewards, ignored channels and roles (new) | **[schema]** |

Compatibility: keep 10–49 XP per message, a 5 minute cooldown, `level = floor(sqrt(xp / 150))` (integer division), and `required = 150 × level²`, or migrated members change level. Do not copy v2's cooldown check: it reads the XP row before creating it, which throws for a new member in release builds.

### 5.7 Starboard

| Done | Feature | Keep from v2 | Upgrade for v3 |
| --- | --- | --- | --- |
| [ ] | Add, update, and remove stars | No self or bot stars; threshold (default 3); NSFW only to NSFW boards; no stars on the board itself; images and reply context; remove the post below threshold, on reaction clear | Several boards per guild, each with its own emoji; also handle deletion of the source message; enforce one board post per message across restarts. |
| [ ] | `/starboard info`, `leaderboard`, `random` | Given and received stats; top 10; random entry | Count in the database instead of in memory, choose a board, check the viewer can see the source channel. |

Data: `DatabaseStarboard`, `DatabaseStarboardItem`. Match custom emoji on ID, not name.

### 5.8 Tags

| Done | Feature | Upgrade for v3 |
| --- | --- | --- |
| [ ] | `/tag get`, `list` | Channel override first, then server-wide; paginate; suppress mentions in tag content. |
| [ ] | `/tag set`, `override` | Modals; write each change to `DatabaseTagHistory`. |
| [ ] | `/tag remove`, `transfer`, `info` | Confirm removal; show history and allow restore. |
| [ ] | Autocomplete | Rank by prefix, then usage. |

Keep: names up to 100 characters; the owner, the server owner, or Manage Messages may manage a tag. Constraints: server-wide is `ChannelId = null`; content is 2000 characters but `DatabaseTagHistory.Content` is 255, so widen it before writing history **[schema]**; add a unique index on guild, channel, and name **[schema]**.

### 5.9 Polls and raffles

| Done | Feature | Keep from v2 | Upgrade for v3 |
| --- | --- | --- | --- |
| [ ] | `/poll` | Modal; 2–4 options; up to 2 hours; change or clear vote | Offer Discord's native polls, or store votes so polls survive restarts and can run longer. V2 did not stop after rejecting a bad option count. |
| [ ] | `/raffle` | Prize, duration, join and leave buttons | Persist entries and end it through a timer; multiple winners; reroll. V2's draw could never pick the last entrant. |

Data: poll and raffle tables plus new timer types **[schema]**.

### 5.10 Snipe

| Done | Feature | Upgrade for v3 |
| --- | --- | --- |
| [ ] | `/snipe`, `/snipeedit`, `/unsnipe`, delete button | Keep 12 hours, ignore bots and webhooks, show image attachments. Check whether `ModCore.Common.Cache/MessageHistory.cs` already covers storage. |

Add: a per-guild switch and per-user opt-out, restrict the delete button to the author, sniper, or moderators, and encrypt cached content.

### 5.11 Welcome, autorole, and member state

| Done | Feature | Keep from v2 | Upgrade for v3 |
| --- | --- | --- | --- |
| [ ] | Welcome message | Placeholders `username`, `mention`, `userid`, `guildname`, `channelname`, `membercount`, `owner-username`, `guild-icon-url`, `channel-count`, `role-count`, `image:`, `embed-title:` | Full message editor with preview; substitute inside every text field of the stored `CreateMessage`; allow only the new member to be pinged. |
| [ ] | Autorole | Applied on join when roles are not being restored | Wait for member screening; skip roles above the bot. |
| [ ] | Role restore | Restore on rejoin, skipping ignored and too-high roles | Skip managed roles and offer a list of dangerous permissions never to restore. |
| [ ] | Nickname restore | Separate toggle | None required. |
| [ ] | Channel override restore | Track overwrites on channel update, channel delete, and guild availability | Respect ignored channels; clean rows for deleted channels. |

State rows are written on member update and leave. After migration, reconcile on guild availability, since rows are stale for the time the bot was offline.

### 5.12 Logging

| Done | Log | V3 field | Upgrade notes |
| --- | --- | --- | --- |
| [ ] | Join and leave | `LogJoins` | Keep the warning for accounts under 30 days; add the invite used. |
| [ ] | Message edit and delete | `LogMessageEdits` | Needs cached content. V2's delete log showed "Original Content Unknown" when content was present. |
| [ ] | Nickname | `LogNicknames` | — |
| [ ] | Server and global avatar | `LogAvatars` | — |
| [ ] | Roles added and removed | `LogRoleAssignment` | Name the actor from the audit log. |
| [ ] | Invite created | `LogInvites` | — |
| [ ] | Moderation actions | `ModlogChannelId` | Produced by the infraction service. |
| [ ] | Channel, server, and role edits (new) | `LogChannels`, `LogGuildEdits`, `LogRoleEdits` | The migrator leaves `LogRoleEdits` off. |

Batch bursts into one message and handle a missing log channel without errors.

### 5.13 Jump links and role menus

| Done | Feature | Upgrade for v3 |
| --- | --- | --- |
| [ ] | Jump-link embeds (disabled, prefixed, always; up to 10; same server) | **Check that the poster can view the source channel.** V2 only checked the bot, so a link could reveal a private channel's content. |
| [ ] | Role menu use: button, then ephemeral select with "Clear roles" | Preselect the member's current roles and apply the difference, so one select adds and removes. Verify each role still belongs to the menu. |
| [ ] | Role menu management: create (name 3–25, up to 25 roles), show, delete, post | Move to the dashboard; store posted message IDs so edits update them **[schema]**. |

Role menus already posted by v2 carry v2 `custom_id` values (`rolemenu` with the menu name). Either parse that format or tell servers to repost.

### 5.14 Invite filtering

| Done | Feature | Upgrade for v3 |
| --- | --- | --- |
| [ ] | Delete other servers' invites, with exempt users, roles, and servers; moderators ignored | Prefer Discord AutoMod rules managed from the dashboard. A custom filter needs settings tables **[schema]** and should record infractions with `source = automod`. |

V2 stored more block categories (IP loggers, booters, shorteners, shock sites) but only filtered invites.

### 5.15 Configuration

| Done | V2 capability | Upgrade for v3 |
| --- | --- | --- |
| [ ] | `/config` entry point | Launch the embedded app. Only the older Shard service has this today. |
| [ ] | Autorole, welcome | Embedded placeholders. The older `ModCore.Services.Web` can read and write both; reuse its validation. |
| [ ] | Levels, logging, starboard, member state, role menus, jump links | Embedded placeholders. The older web app only reads them. |
| [ ] | Nickname approval channel | No category yet; add one. |
| [ ] | Mod log channel (new as a separate setting) | Add under Infractions. |
| [ ] | Export configuration | `GuildDump` exists in the older web app; add it here and review what it exposes. |
| [ ] | Reset with confirmation | Reset settings only; never delete infractions, levels, or tags implicitly. |
| [ ] | Developer-only access | `App.tsx` hides the app from everyone but one user ID. Replace with a `Manage Server` check, enforced on the server. |

### 5.16 Owner and operations

| Done | Feature | Proposal |
| --- | --- | --- |
| [ ] | New server report, bot ratio over 25%, "Leave Guild" button | Keep, as an operations feature. Restrict the button to owners. `DatabaseGuildBlacklist` exists as a class without a table **[schema]**. |
| [ ] | Status "Watching N servers" | Set from gateway counts. |
| [ ] | `eval` | Drop unless still needed; it is remote code execution on a multi-service system. |
| [ ] | `grantxp` | Keep as an owner command if wanted. |
| [ ] | `nukeban` | Keep only with confirmation and one infraction per server. |
| [ ] | `clear`, `exit` | Replace with deployment tooling. |
| [ ] | Tag import (`HansTagImport/`) | One-off; do not port unless a server still needs it. |
| [ ] | `--migrate`, `--fixdata` | Covered by EF migrations. `--fixdata` repaired star rows and dead guilds; consider running it on v2 before migrating. |
| [ ] | `/api/ping`, `prefix`, `invite`, `invite/redirect`, `permissions`, `metadata` | Confirm whether anything still calls them before retiring. |
| [ ] | Guild data retention (new) | `TimerTypes.GuildDataDeletion` and `LastSeenAt` exist; nothing handles them. |

### 5.17 V3-only work

Ban appeals, tickets, profile settings, and birthdays appear in v3 models or UI and are not v2 parity. Appeals connect to infractions (section 4); plan the others separately.

## 6. Schema proposals

None of these are applied. All are additive.

| Proposal | Needed for |
| --- | --- |
| Infraction timestamp, case number, expiry, revocation, source, evidence | Infraction system |
| Escalation rules | Automatic actions |
| Widen `DatabaseTagHistory.Content`; unique tag index | Tags |
| Poll and raffle tables; new timer types | Persistent polls and raffles |
| Ignored roles and channels | Member state, levels |
| Level role rewards | Levels |
| Role menu posted messages | Editable menus |
| Filter settings | Invite filtering, if not using Discord AutoMod |
| Guild blacklist table | Operations |
| Feedback table | `/contact` history |

## 7. Suggested order

1. A trial migration on a copy of v2 data (the migrator fixes are done).
2. Foundations: interaction routing, gateway events, error handling, permission checks.
3. Infraction service and record columns, then all moderation and purge commands.
4. Timers and reminders, including unbans. Required before migrated timers go live.
5. Logging and member state, because data goes stale while they are absent.
6. Tags, levels, starboard, welcome, role menus, each with its dashboard page.
7. General, info, context menu, poll, and raffle commands.

## 8. Decisions needed

- Which schema proposals are accepted?
- Invite filtering: Discord AutoMod or our own?
- Polls: Discord's native polls or persisted custom ones?
- Keep `eval` and `nukeban`?
- Do servers repost role menus, or does v3 read v2 `custom_id` values?
- How long are infractions and cached messages kept?

## Completion criteria

A feature is done when its behavior works through v3 patterns from its real command, event, or dashboard entry point; authorization and failure handling are covered; migrated data behaves as it did; and material behavior changes are written down. Track implementation and runtime verification separately.
