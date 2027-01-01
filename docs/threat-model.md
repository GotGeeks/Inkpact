# Threat model

What Inkpact protects, against whom, and what it does not protect against. For anyone who wants to run it or work on it.

Each point has a number, such as **S3**. The table under [Where to find it](#where-to-find-it) names the code behind each point and the test that fails when it breaks. A test also checks that this table is complete. How each part works in detail is in [the architecture](architecture.md), under "Security from day one".

Found a problem? Please [report it privately](../.github/SECURITY.md).

## In short

- Notes are visible to the people you share them with, **and to whoever runs the server**. There is no end-to-end encryption.
- Inkpact is made to be reachable from the internet, behind a proxy with HTTPS.
- Nobody outside has audited it. It is the work of one maintainer, with many automated tests.
- What it does not protect against is under [Accepted risks](#accepted-risks). Read that part before you decide.

## What is worth protecting

- **The notes,** with their titles, files, tags and older versions.
- **The accounts:** passwords, sessions, and the links that work like a key (invites, share links, a new password).
- **Who is here:** the names and addresses of the people on a server.
- **The server** itself, and the other things in its network.

## Who is trusted

- **Whoever runs the server:** with everything. They have the database, the files and the backups.
- **The administrator,** in the app: with accounts, not with notes. The administrator's page shows numbers, names and addresses, and the title of a page only if they could open that page anyway.
- **The owner of a workspace:** with everything in that workspace, and with who gets in.
- **The identity provider,** if you set one: with every account that is linked to it.
- **The mail server,** if you set one: with links for a new password, and with the titles in reminders.
- **Your own browser and device.** Someone who controls those can do what you can.

## A stranger

Someone who can reach the address and has no account.

- **S1. Opens a page or file without signing in.** Every address of the server names who may use it, or stands on a short, reviewed list of those that need no login. An address that does neither is refused.
- **S2. Is first at a new server.** The first account, the administrator, needs a code from the server's settings or log. After that, setup is closed for good.
- **S3. Guesses passwords.** Ten attempts a minute from one network address. Five wrong passwords lock that email address for a minute, then longer, up to fifteen. Passwords are at least 12 characters and stored with Argon2id.
- **S4. Finds out who has an account.** A login and a forgotten password give the same answer for every address, whether it has an account or not.
- **S5. Misuses "Forgot your password?".** The link goes to the mailbox only, works once and for an hour, and leads to the address in the server's settings, never to one from the request.
- **S6. Makes up a session.** A session is 32 random bytes in a cookie that scripts cannot read. Without a session at the server, a cookie is worth nothing.
- **S7. Guesses an invite.** An invite is 32 random bytes as well, for one address, once, for seven days. Trying is limited as for a login.
- **S8. Reads the metrics.** They are off until you set a token, and then open only with that token.
- **S9. Finds an invite in a log.** Its key is in the part of the address after the `#`, which a browser does not send. No address of the server takes a key.
- **S10. Gets in with an account of the demo.** Everyone knows those passwords, so only a demo has the accounts. They are made by a separate program that refuses every other server, and the setting `Demo__Enabled` by itself makes none. The demo's compose file lets only the computer it runs on get in.

## Someone with a share link

They have no account, and see one page and what is below it.

- **L1. Looks outside the shared page.** The link's session works for the addresses of that link only. A page above, beside or outside it looks as if it does not exist.
- **L2. Writes with a link that only reads.** Changes and files are refused.
- **L3. Goes on after the link ended.** Revoking it, its end date, or its maker losing their role closes an open page too.
- **L4. Guesses the link's password.** Five wrong ones lock the link for a while.
- **L5. Finds out who works here.** They see that others are on the page, without a name.
- **L6. Finds the link in a log.** The key is in the part of the address after the `#`, which a browser does not send.

## Someone with an account

Someone you let in, who wants more than they were given.

- **A1. Opens the workspace of someone else.** It looks as if it does not exist, in the app and over the live connection.
- **A2. Changes something as a viewer.** Refused, for every action and for live editing.
- **A3. Looks around from one shared page.** Search, tags, backlinks and history show only what they may open.
- **A4. Gives others more than they have.** A share or link counts only while its maker has at least that role themselves.
- **A5. Copies a file from a page they may not read,** by its number. It is left out as if it did not exist.
- **A6. Poses as someone else** on a page. The server says who is there, not the browser.
- **A7. Sends broken or crafted changes.** Changes are decoded in a separate process that cannot read other files, see the server's settings or start programs. A change that does not decode is set aside, and the page goes on.
- **A8. Sends far too much.** Messages, their number, open connections and the size of a page have a limit.
- **A9. Destroys a shared page.** Older versions bring it back. What is deleted stays in the trash for 30 days, and only the owner of the workspace can delete it for good sooner.
- **A10. Becomes administrator.** Everything of the administrator asks the database each time. Nothing in the app hands that role out.
- **A11. Lets the server call an address of their choice.** The server connects to four kinds of hosts only: GitHub for updates, the push services on a list, your identity provider and your mail server.

## Someone who was removed, and a stolen session

- **R1. Goes on in a page that was open.** Removing a member or taking a share away ends it at once.
- **R2. Comes back after being blocked.** Every session ends, and the share links and invites they made stop working.
- **R3. Uses a lost or stolen device.** You sign that device out under Settings. A new password signs out every other device. What was saved on it is another matter: see [Accepted risks](#accepted-risks).
- **R4. Uses an old mailbox.** After a change of address, links for a new password go to the new one, and older links stop working.

## Another website

A page elsewhere that you visit while you are signed in.

- **W1. Acts in your name.** Every change needs a token that only Inkpact's own page can read, and a kind of request that another site cannot send.
- **W2. Listens in over the live connection.** The server accepts that connection only from its own address.
- **W3. Shows Inkpact in a frame** and lets you click on something else. No page can show it in a frame.
- **W4. Sends you on after signing in.** Only to a page of Inkpact itself.
- **W5. Is opened from a link in a note.** It opens in a new tab that cannot reach the one you came from.

## Something that is pasted, uploaded or imported

- **C1. A script in what you paste.** Only the few kinds of markup that the editor knows are kept. Should something slip through, the browser still refuses to run it, as the page allows no scripts but its own.
- **C2. A link that runs code.** A link is a web address, a mail address or a page of Inkpact. That is checked again when it is opened, as it can come from someone else's browser.
- **C3. A file that is a web page.** Only recognised pictures are shown. Everything else is downloaded, whatever the sender calls it, and may load and run nothing.
- **C4. A Joplin export made to do harm.** Nothing in it is unpacked to disk by name, links in the archive are not followed, and its content goes through the same rules as a paste.
- **C5. A file name made to do harm.** Names are cleaned when a file is added, and again in an export.
- **C6. A name that adds a receiver to a mail.** Nothing in a mail can add a header or an address.

## The systems around it

- **O1. The identity provider gets something wrong, or someone copies its answer.** Who signed it, for whom, and when are checked. An answer works once and only in the browser that asked. The email address or name in it opens no account.
- **O2. The push service reads along.** A notification is encrypted for your browser. The service sees that there is one, not what it says.
- **O3. Someone listens between the server and your mail server.** Mail goes out encrypted and to the right certificate, or not at all. You can turn that off, for a mail server without a password in your own network.
- **O4. Someone reads the log.** It holds no text of notes, titles, search words, typed addresses, passwords or keys. The code for the first account is the one exception.
- **O5. A dependency turns bad.** The images, build steps and npm packages it is made with are named by their content, and NuGet packages by their version. New npm versions wait a day, and no npm package runs a script when it is installed. In the container the app is not root, cannot write outside its own folder, and with the compose file the database cannot be reached from outside.
- **O6. Someone finds a backup.** They can read everything in it, see below. They cannot sign in with it: passwords, sessions and links are stored as hashes. Only the app's own user can read the dumps on the server. Dumps from before sessions were stored that way are an [accepted risk](#accepted-risks).

## Accepted risks

What Inkpact does not protect against. Some of it cannot be solved in an app that you run yourself, some of it is a choice.

**On the server**

- **Whoever runs the server can read everything.** So can anyone with access to the database, the `/data` folder or a backup. Inkpact encrypts none of them: use an encrypted disk, and encrypt your backups.
- **What you delete for good is still in the dumps from before that.** The daily ones are gone after a week. The newest seven that you made yourself stay however old they are, and those the app makes before a migration stay until you delete them. [The guide](guides/backup.md#good-to-know) says more.
- **A dump from before the migration `HashSessionKeys` can still open a session** that was open then and has not ended since, for whoever also has `/data/keys`. The dump made just before that migration is one of them. [The guide](guides/backup.md#good-to-know) says what to do with it.
- **A PostgreSQL of your own can be open to your network,** as on Unraid when the app reaches it at the server's address. Then its password is all that protects the notes: take a long one, or put both on a network of their own.
- **There is no protection against a flood of requests.** If you expect one, put something in front that can handle it.
- **Someone with an account can fill the disk.** You can limit their files (`Storage__QuotaPerPerson`, off by default), but not text and versions.
- **Without HTTPS, everyone in the network can read along,** passwords included. Plain HTTP works because many people start that way at home. Do not use it beyond that.
- **Addresses in your own network are taken at their word** about who a request comes from, because that is where a proxy usually is. Someone there can get around the limit per network address, and put a wrong address in the security log. The lock per email address still holds. Set `Network__TrustedProxies__0` to your proxy's address to close this.

**With accounts**

- **There is no second step at login.** An identity provider can add one, and you can then turn passwords off.
- **Whoever controls the identity provider** can sign in as everyone who linked an account.
- **Someone you remove at the identity provider stays signed in here,** and a password they have here keeps working. Block them in Inkpact as well.
- **Someone who knows your address can keep you from signing in** for up to fifteen minutes at a time, by typing wrong passwords. Devices that are signed in are not affected. They can also use up your five mails a day for a new password; the administrator can still send one. The password of a share link can be locked in the same way by anyone who has the link.
- **Some people can find out whether an address has an account:** the owner of a workspace by inviting it, an editor by sharing with it, and everyone by asking for it as their own new address. All of them were let in by someone.
- **The security log keeps network addresses and browsers for a year** (`Audit__RetentionDays`).

**With what you share**

- **What someone could read, they can keep.** Taking a share away does not take back what they saw, copied or saved.
- **A page is shared with its older versions,** also those from before you shared it. What you took out first can still be read in them. A share link shows no versions.
- **Photos keep what the camera put in them,** often also the place where they were taken. Anyone who can open the page can download the photo with it.
- **Someone who can add pages to your list could guess the title of a page they may not open,** if they can also watch your connection. The list is sent compressed, and its size changes a little when a title they make up looks like another one in it. It takes many tries, and only for titles: the list holds no text of notes, passwords or keys.
- **A reminder by mail has the title of the page,** which every mail server on the way can read. It is off until you turn it on.

**On your devices**

- **Pages you opened are saved in the browser,** for when there is no connection, and are not encrypted there. Signing out on the device itself removes them, except changes that never reached the server. **Signing a device out from elsewhere does not remove them.** Lock your phone and encrypt your laptop.

## Where to find it

| | Code | Test that fails when it breaks |
| --- | --- | --- |
| S1 | [PermissionService.cs](../server/src/Inkpact.Api/Permissions/PermissionService.cs) | [EndpointPolicyTests](../server/tests/Inkpact.Api.Tests/Permissions/EndpointPolicyTests.cs): `Every_endpoint_of_the_app_names_a_policy_or_is_reviewed_as_anonymous`<br>[AuthEndpointTests](../server/tests/Inkpact.Api.Tests/Auth/AuthEndpointTests.cs): `An_endpoint_without_its_own_policy_is_denied_by_default` |
| S2 | [AuthenticationSetup.cs](../server/src/Inkpact.Api/Auth/AuthenticationSetup.cs) | [AuthEndpointTests](../server/tests/Inkpact.Api.Tests/Auth/AuthEndpointTests.cs): `Setup_with_the_wrong_code_is_refused_and_creates_nothing`<br>[AuthEndpointTests](../server/tests/Inkpact.Api.Tests/Auth/AuthEndpointTests.cs): `Setup_is_closed_once_an_account_exists` |
| S3 | [LoginThrottling.cs](../server/src/Inkpact.Api/Auth/LoginThrottling.cs)<br>[PasswordHashing.cs](../server/src/Inkpact.Api/Auth/PasswordHashing.cs) | [LoginThrottlingTests](../server/tests/Inkpact.Api.Tests/Auth/LoginThrottlingTests.cs): `The_fifth_wrong_password_locks_the_address_for_a_minute_even_against_the_right_password`<br>[AddressRateLimitTests](../server/tests/Inkpact.Api.Tests/Auth/LoginThrottlingTests.cs): `One_address_may_only_try_so_often_whatever_emails_it_tries`<br>[AddressRateLimitTests](../server/tests/Inkpact.Api.Tests/Auth/LoginThrottlingTests.cs): `Someone_who_is_no_proxy_cannot_pretend_to_be_many_addresses`<br>[PasswordHashingTests](../server/tests/Inkpact.Api.Tests/Auth/PasswordHashingTests.cs): `The_hash_is_argon2id_with_the_owasp_parameters` |
| S4 | [AuthEndpoints.cs](../server/src/Inkpact.Api/Auth/AuthEndpoints.cs)<br>[PasswordResetEndpoints.cs](../server/src/Inkpact.Api/Auth/PasswordResetEndpoints.cs) | [AuthEndpointTests](../server/tests/Inkpact.Api.Tests/Auth/AuthEndpointTests.cs): `A_wrong_password_and_an_unknown_email_get_the_same_answer`<br>[LoginThrottlingTests](../server/tests/Inkpact.Api.Tests/Auth/LoginThrottlingTests.cs): `An_address_without_an_account_behaves_exactly_like_one_with_an_account`<br>[PasswordResetTests](../server/tests/Inkpact.Api.Tests/Mail/PasswordResetTests.cs): `The_answer_is_the_same_whether_or_not_there_is_an_account` |
| S5 | [PasswordResets.cs](../server/src/Inkpact.Api/Auth/PasswordResets.cs) | [PasswordResetTests](../server/tests/Inkpact.Api.Tests/Mail/PasswordResetTests.cs): `No_request_decides_where_the_link_leads`<br>[PasswordResetTests](../server/tests/Inkpact.Api.Tests/Mail/PasswordResetTests.cs): `A_link_works_once`<br>[PasswordResetTests](../server/tests/Inkpact.Api.Tests/Mail/PasswordResetTests.cs): `A_link_works_for_an_hour` |
| S6 | [PostgresTicketStore.cs](../server/src/Inkpact.Api/Auth/PostgresTicketStore.cs) | [PostgresTicketStoreTests](../server/tests/Inkpact.Api.Tests/Auth/PostgresTicketStoreTests.cs): `The_key_is_long_random_and_url_safe`<br>[AuthCookieTests](../server/tests/Inkpact.Api.Tests/Auth/AuthCookieTests.cs): `Over_https_the_cookie_is_host_prefixed_secure_http_only_and_lax`<br>[AuthEndpointTests](../server/tests/Inkpact.Api.Tests/Auth/AuthEndpointTests.cs): `A_forged_cookie_does_not_sign_in` |
| S7 | [InviteEndpoints.cs](../server/src/Inkpact.Api/Permissions/InviteEndpoints.cs) | [InviteEndpointTests](../server/tests/Inkpact.Api.Tests/Permissions/InviteEndpointTests.cs): `An_unknown_or_malformed_link_is_not_found`<br>[InviteEndpointTests](../server/tests/Inkpact.Api.Tests/Permissions/InviteEndpointTests.cs): `Reading_links_is_limited_per_address_as_login_is_and_counted_apart`<br>[InviteEndpointTests](../server/tests/Inkpact.Api.Tests/Permissions/InviteEndpointTests.cs): `An_expired_or_used_link_makes_no_account` |
| S8 | [MetricsEndpoints.cs](../server/src/Inkpact.Api/Metrics/MetricsEndpoints.cs) | [MetricsEndpointTests](../server/tests/Inkpact.Api.Tests/Metrics/MetricsEndpointTests.cs): `Only_the_token_opens_them`<br>[MetricsEndpointTests](../server/tests/Inkpact.Api.Tests/Metrics/MetricsEndpointTests.cs): `Without_a_token_in_the_settings_the_address_is_not_there_and_nothing_listens` |
| S9 | [InviteEndpoints.cs](../server/src/Inkpact.Api/Permissions/InviteEndpoints.cs)<br>[useInviteToken.ts](../web/src/composables/useInviteToken.ts) | [InviteEndpointTests](../server/tests/Inkpact.Api.Tests/Permissions/InviteEndpointTests.cs): `The_token_is_not_taken_from_the_address`<br>[EndpointPolicyTests](../server/tests/Inkpact.Api.Tests/Permissions/EndpointPolicyTests.cs): `Every_endpoint_of_the_app_names_a_policy_or_is_reviewed_as_anonymous`<br>[OidcInviteTests](../server/tests/Inkpact.Api.Tests/Auth/Oidc/OidcInviteTests.cs): `The_provider_lets_the_person_sign_in_again_and_is_told_nothing_of_the_invite`<br>[invites.spec.ts](../web/e2e/invites.spec.ts): "the key of an invite is in no address on the way, for someone new and for someone who signs in first"<br>[oidc.spec.ts](../web/e2e/oidc.spec.ts): "someone new takes an invite with the button and is in the shared workspace" |
| S10 | [DemoMode.cs](../server/src/Inkpact.Api/Demo/DemoMode.cs)<br>[seed.ts](../web/demo/seed.ts) | [DemoModeTests](../server/tests/Inkpact.Api.Tests/Demo/DemoModeTests.cs): `The_setting_makes_no_accounts_so_a_server_with_real_ones_stays_closed`<br>[seed.test.ts](../web/demo/seed.test.ts): "leaves a server alone that is no demo, or that is filled" |
| L1 | [LinkPermissions.cs](../server/src/Inkpact.Api/ShareLinks/LinkPermissions.cs) | [LinkGuestTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkGuestTests.cs): `A_guest_finds_no_page_above_beside_or_outside_the_link_nor_one_in_the_trash`<br>[LinkGuestTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkGuestTests.cs): `The_cookie_is_read_by_no_endpoint_of_the_ordinary_api`<br>[LinkSyncTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkSyncTests.cs): `A_guest_cannot_subscribe_to_a_page_outside_the_link` |
| L2 | [LinkGuestEndpoints.cs](../server/src/Inkpact.Api/ShareLinks/LinkGuestEndpoints.cs) | [LinkSyncTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkSyncTests.cs): `A_guest_with_a_view_link_reads_and_their_update_is_refused_and_not_stored`<br>[LinkGuestTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkGuestTests.cs): `A_view_link_adds_no_file_and_no_link_adds_one_outside_its_pages` |
| L3 | [LinkShareEndpoints.cs](../server/src/Inkpact.Api/ShareLinks/LinkShareEndpoints.cs)<br>[SyncHub.cs](../server/src/Inkpact.Api/Sync/SyncHub.cs) | [LinkSyncTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkSyncTests.cs): `Revoking_a_link_closes_its_sockets_at_once_and_only_its_own`<br>[LinkSyncTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkSyncTests.cs): `An_expired_link_closes_its_sockets_without_waiting_for_anyone_to_ask`<br>[LinkSyncTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkSyncTests.cs): `A_creator_who_is_removed_closes_the_sockets_of_their_links` |
| L4 | [LinkOpenEndpoints.cs](../server/src/Inkpact.Api/ShareLinks/LinkOpenEndpoints.cs) | [LinkOpenTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkOpenTests.cs): `Five_wrong_passwords_lock_the_link_for_a_minute_even_for_the_right_one_and_then_it_opens_again` |
| L5 | [Presence.cs](../server/src/Inkpact.Api/Sync/Presence.cs) | [LinkSyncTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkSyncTests.cs): `A_guest_and_the_members_see_each_other_and_the_guest_gets_no_name_and_no_id` |
| L6 | [LinkOpenEndpoints.cs](../server/src/Inkpact.Api/ShareLinks/LinkOpenEndpoints.cs) | [LinkEndpointTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkEndpointTests.cs): `A_link_is_made_and_the_token_is_in_the_fragment_of_its_address_once`<br>[LinkOpenTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkOpenTests.cs): `The_token_is_not_taken_from_the_address` |
| A1 | [PermissionEndpointExtensions.cs](../server/src/Inkpact.Api/Permissions/PermissionEndpointExtensions.cs) | [RoleFilterTests](../server/tests/Inkpact.Api.Tests/Permissions/RoleFilterTests.cs): `A_workspace_nobody_knows_gives_the_same_answer_as_one_that_is_not_yours`<br>[SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `A_page_in_someone_elses_workspace_is_not_found_and_its_updates_are_not_sent` |
| A2 | [PermissionEndpointExtensions.cs](../server/src/Inkpact.Api/Permissions/PermissionEndpointExtensions.cs)<br>[SyncHub.cs](../server/src/Inkpact.Api/Sync/SyncHub.cs) | [RoleFilterTests](../server/tests/Inkpact.Api.Tests/Permissions/RoleFilterTests.cs): `Every_role_against_every_minimum`<br>[SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `A_viewer_receives_the_page_but_their_updates_are_refused_and_not_stored` |
| A3 | [PermissionService.cs](../server/src/Inkpact.Api/Permissions/PermissionService.cs) | [VisiblePagesEndpointTests](../server/tests/Inkpact.Api.Tests/Permissions/VisiblePagesEndpointTests.cs): `Search_finds_what_the_guest_may_see_and_nothing_else`<br>[VisiblePagesEndpointTests](../server/tests/Inkpact.Api.Tests/Permissions/VisiblePagesEndpointTests.cs): `The_tags_of_a_guest_are_those_of_the_pages_they_see_with_the_count_of_those_pages`<br>[SharedPageEndpointTests](../server/tests/Inkpact.Api.Tests/Pages/SharedPageEndpointTests.cs): `A_backlink_shows_its_parents_title_only_to_someone_who_may_see_the_parent`<br>[SharedPageEndpointTests](../server/tests/Inkpact.Api.Tests/Pages/SharedPageEndpointTests.cs): `A_page_s_history_names_only_the_places_the_reader_may_see` |
| A4 | [ShareEndpoints.cs](../server/src/Inkpact.Api/Permissions/ShareEndpoints.cs)<br>[LinkPermissions.cs](../server/src/Inkpact.Api/ShareLinks/LinkPermissions.cs) | [PageRoleTests](../server/tests/Inkpact.Api.Tests/Permissions/PageRoleTests.cs): `The_role_always_matches_a_plain_model_of_the_rules`<br>[LinkRoleTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkRoleTests.cs): `A_link_never_gives_more_than_its_creator_has` |
| A5 | [AttachmentService.cs](../server/src/Inkpact.Api/Attachments/AttachmentService.cs) | [AttachmentAdoptTests](../server/tests/Inkpact.Api.Tests/Attachments/AttachmentAdoptTests.cs): `A_file_on_a_page_the_caller_cannot_read_is_left_out_like_an_unknown_one`<br>[AttachmentEndpointTests](../server/tests/Inkpact.Api.Tests/Attachments/AttachmentEndpointTests.cs): `A_stranger_gets_not_found_for_the_page_and_its_files_and_stores_nothing` |
| A6 | [Presence.cs](../server/src/Inkpact.Api/Sync/Presence.cs) | [SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `Nobody_can_pose_as_someone_else_or_take_them_away` |
| A7 | [SidecarPermissions.cs](../server/src/Inkpact.Api/Crdt/SidecarPermissions.cs)<br>[Compactor.cs](../server/src/Inkpact.Api/Compaction/Compactor.cs) | [YjsSidecarTests](../server/tests/Inkpact.Api.Tests/Crdt/YjsSidecarTests.cs): `The_child_runs_under_the_permission_model_and_can_only_read_its_own_folder`<br>[YjsSidecarTests](../server/tests/Inkpact.Api.Tests/Crdt/YjsSidecarTests.cs): `The_child_does_not_inherit_the_environment_of_the_server`<br>[BadUpdateTests](../server/tests/Inkpact.Api.Tests/Compaction/BadUpdateTests.cs): `A_bad_update_is_set_aside_and_the_rest_is_folded` |
| A8 | [SyncOptions.cs](../server/src/Inkpact.Api/Sync/SyncOptions.cs) | [SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `A_message_over_the_size_limit_closes_the_socket`<br>[SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `A_socket_that_sends_too_fast_is_closed`<br>[SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `A_person_may_not_open_more_sockets_than_the_limit_and_a_closed_one_frees_its_slot`<br>[SyncPageLimitTests](../server/tests/Inkpact.Api.Tests/Sync/SyncPageLimitTests.cs): `An_update_that_would_cross_the_limit_is_refused_and_neither_stored_nor_relayed` |
| A9 | [HistoryRestore.cs](../server/src/Inkpact.Api/History/HistoryRestore.cs)<br>[PageEndpoints.cs](../server/src/Inkpact.Api/Pages/PageEndpoints.cs) | [HistoryRestoreTests](../server/tests/Inkpact.Api.Tests/History/HistoryRestoreTests.cs): `A_restore_puts_back_the_content_and_title_and_keeps_the_page_as_it_was_in_a_protected_version`<br>[PageDeletionEndpointTests](../server/tests/Inkpact.Api.Tests/Pages/PageDeletionEndpointTests.cs): `Nobody_but_the_owner_deletes_for_good` |
| A10 | [PermissionService.cs](../server/src/Inkpact.Api/Permissions/PermissionService.cs) | [RoleFilterTests](../server/tests/Inkpact.Api.Tests/Permissions/RoleFilterTests.cs): `The_admin_policy_follows_the_database_flag`<br>[PeopleEndpointTests](../server/tests/Inkpact.Api.Tests/Admin/PeopleEndpointTests.cs): `Everything_under_admin_is_for_the_administrator_only` |
| A11 | [PushOptions.cs](../server/src/Inkpact.Api/Push/PushOptions.cs)<br>[PushSetup.cs](../server/src/Inkpact.Api/Push/PushSetup.cs) | [OutgoingRequestsTests](../server/tests/Inkpact.Api.Tests/Security/OutgoingRequestsTests.cs): `Only_the_four_places_that_were_looked_at_connect_to_another_host`<br>[PushOptionsTests](../server/tests/Inkpact.Api.Tests/Push/PushOptionsTests.cs): `Any_other_endpoint_is_not_allowed`<br>[PushSenderTests](../server/tests/Inkpact.Api.Tests/Push/PushSenderTests.cs): `The_push_client_follows_no_redirect_and_has_a_timeout` |
| R1 | [SyncHub.cs](../server/src/Inkpact.Api/Sync/SyncHub.cs) | [SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `Removal_or_leaving_ends_the_open_pages_of_that_workspace_and_keeps_the_socket`<br>[SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `A_share_taken_away_ends_its_subtree_only_and_drops_what_was_on_its_way` |
| R2 | [PeopleEndpoints.cs](../server/src/Inkpact.Api/Admin/PeopleEndpoints.cs) | [PeopleEndpointTests](../server/tests/Inkpact.Api.Tests/Admin/PeopleEndpointTests.cs): `A_blocked_person_is_out_on_every_device_and_cannot_sign_in_until_unblocked`<br>[PeopleEndpointTests](../server/tests/Inkpact.Api.Tests/Admin/PeopleEndpointTests.cs): `A_link_of_a_blocked_person_opens_nothing_until_they_are_unblocked`<br>[PeopleEndpointTests](../server/tests/Inkpact.Api.Tests/Admin/PeopleEndpointTests.cs): `An_invite_of_a_blocked_person_cannot_be_read_or_taken_until_they_are_unblocked` |
| R3 | [AccountEndpoints.cs](../server/src/Inkpact.Api/Account/AccountEndpoints.cs) | [SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `Signing_out_another_device_from_the_settings_closes_its_sockets_and_only_those`<br>[PasswordChangeTests](../server/tests/Inkpact.Api.Tests/Account/PasswordChangeTests.cs): `The_right_current_password_changes_it_and_signs_out_every_other_device_but_this_one` |
| R4 | [EmailChangeEndpoints.cs](../server/src/Inkpact.Api/Account/EmailChangeEndpoints.cs) | [EmailChangeTests](../server/tests/Inkpact.Api.Tests/Mail/EmailChangeTests.cs): `Reset_links_go_to_the_new_mailbox_and_those_from_before_do_not_work` |
| W1 | [CsrfProtection.cs](../server/src/Inkpact.Api/Auth/CsrfProtection.cs)<br>[JsonOnlyApi.cs](../server/src/Inkpact.Api/Auth/JsonOnlyApi.cs) | [CsrfTests](../server/tests/Inkpact.Api.Tests/Auth/CsrfTests.cs): `A_state_change_without_a_token_is_refused`<br>[AuthEndpointTests](../server/tests/Inkpact.Api.Tests/Auth/AuthEndpointTests.cs): `A_cross_site_form_post_cannot_log_anyone_out` |
| W2 | [SyncEndpoints.cs](../server/src/Inkpact.Api/Sync/SyncEndpoints.cs) | [SyncOriginTests](../server/tests/Inkpact.Api.Tests/Sync/SyncOriginTests.cs): `Any_other_origin_is_refused`<br>[SyncHubTests](../server/tests/Inkpact.Api.Tests/Sync/SyncHubTests.cs): `A_socket_from_another_origin_is_refused` |
| W3 | [SecurityHeaders.cs](../server/src/Inkpact.Api/Security/SecurityHeaders.cs) | [SecurityHeadersTests](../server/tests/Inkpact.Api.Tests/Security/SecurityHeadersTests.cs): `The_content_security_policy_is_strict`<br>[csp.spec.ts](../web/e2e/csp.spec.ts): "the app cannot be framed, not even by itself" |
| W4 | [router.ts](../web/src/router.ts) | [router.test.ts](../web/src/router.test.ts): "never follows a redirect to another site"<br>[OidcLoginTests](../server/tests/Inkpact.Api.Tests/Auth/Oidc/OidcLoginTests.cs): `The_address_to_go_on_to_is_only_ever_passed_to_our_own_login_page` |
| W5 | [linkOpening.ts](../web/src/editor/linkOpening.ts) | [linkOpening.test.ts](../web/src/editor/linkOpening.test.ts): "opens another site in a new tab that cannot reach this one" |
| C1 | [sanitize.ts](../web/src/editor/sanitize.ts)<br>[SecurityHeaders.cs](../server/src/Inkpact.Api/Security/SecurityHeaders.cs) | [sanitize.test.ts](../web/src/editor/sanitize.test.ts): "leaves only allowed content in the document after a hostile paste"<br>[csp.spec.ts](../web/e2e/csp.spec.ts): "the suite sees inline script and inline style being blocked" |
| C2 | [links.ts](../web/src/editor/links.ts) | [linkOpening.test.ts](../web/src/editor/linkOpening.test.ts): "does not open an address the editor does not allow, whoever put it in the document" |
| C3 | [AttachmentFiles.cs](../server/src/Inkpact.Api/Attachments/AttachmentFiles.cs)<br>[UserFiles.cs](../server/src/Inkpact.Api/Security/UserFiles.cs) | [AttachmentEndpointTests](../server/tests/Inkpact.Api.Tests/Attachments/AttachmentEndpointTests.cs): `Anything_that_is_not_a_recognised_image_is_only_ever_a_download`<br>[AttachmentEndpointTests](../server/tests/Inkpact.Api.Tests/Attachments/AttachmentEndpointTests.cs): `The_type_the_client_claims_for_the_file_is_ignored`<br>[SecurityHeadersTests](../server/tests/Inkpact.Api.Tests/Security/SecurityHeadersTests.cs): `The_policy_for_uploaded_files_lets_them_load_and_run_nothing` |
| C4 | [JexArchive.cs](../server/src/Inkpact.Api/Import/JexArchive.cs)<br>[ContentRules.cs](../server/src/Inkpact.Api/Import/ContentRules.cs) | [JexArchiveTests](../server/tests/Inkpact.Api.Tests/Import/JexArchiveTests.cs): `Files_that_are_not_items_are_left_alone_and_nothing_is_extracted`<br>[JexArchiveTests](../server/tests/Inkpact.Api.Tests/Import/JexArchiveTests.cs): `Links_and_directories_in_the_archive_are_not_followed`<br>[HostileContentTests](../server/tests/Inkpact.Api.Tests/Import/HostileContentTests.cs): `Whatever_the_input_the_document_is_made_of_the_editors_own_nodes_and_the_sidecar_takes_it` |
| C5 | [AttachmentFiles.cs](../server/src/Inkpact.Api/Attachments/AttachmentFiles.cs)<br>[ExportNames.cs](../server/src/Inkpact.Api/Export/ExportNames.cs) | [AttachmentFilesTests](../server/tests/Inkpact.Api.Tests/Attachments/AttachmentFilesTests.cs): `A_name_is_cleaned_to_something_safe_everywhere`<br>[ExportNamesTests](../server/tests/Inkpact.Api.Tests/Export/ExportNamesTests.cs): `A_title_becomes_a_name_valid_everywhere` |
| C6 | [MailSender.cs](../server/src/Inkpact.Api/Mail/MailSender.cs) | [MailSenderTests](../server/tests/Inkpact.Api.Tests/Mail/MailSenderTests.cs): `Nothing_in_a_mail_adds_a_header_or_a_receiver` |
| O1 | [OidcSetup.cs](../server/src/Inkpact.Api/Auth/Oidc/OidcSetup.cs) | [OidcAnswerTests](../server/tests/Inkpact.Api.Tests/Auth/Oidc/OidcAnswerTests.cs): `A_token_that_is_not_right_signs_nobody_in`<br>[OidcAnswerTests](../server/tests/Inkpact.Api.Tests/Auth/Oidc/OidcAnswerTests.cs): `An_answer_works_only_in_the_browser_that_started_it_and_once`<br>[OidcLoginTests](../server/tests/Inkpact.Api.Tests/Auth/Oidc/OidcLoginTests.cs): `The_administrators_email_address_and_name_in_a_token_open_nothing` |
| O2 | [PushSender.cs](../server/src/Inkpact.Api/Push/PushSender.cs) | [PushSenderTests](../server/tests/Inkpact.Api.Tests/Push/PushSenderTests.cs): `A_message_is_posted_encrypted_with_the_headers_push_services_ask_for` |
| O3 | [MailSender.cs](../server/src/Inkpact.Api/Mail/MailSender.cs)<br>[MailOptions.cs](../server/src/Inkpact.Api/Mail/MailOptions.cs) | [MailSenderTests](../server/tests/Inkpact.Api.Tests/Mail/MailSenderTests.cs): `Without_the_encryption_that_is_set_nothing_is_sent`<br>[MailSenderTests](../server/tests/Inkpact.Api.Tests/Mail/MailSenderTests.cs): `A_certificate_of_nobody_known_is_refused_before_the_login`<br>[MailOptionsTests](../server/tests/Inkpact.Api.Tests/Mail/MailOptionsTests.cs): `A_password_never_goes_out_unencrypted` |
| O4 | [appsettings.json](../server/src/Inkpact.Api/appsettings.json) | [LogContentTests](../server/tests/Inkpact.Api.Tests/Logging/LogContentTests.cs): `No_log_entry_holds_what_a_person_wrote_or_typed` |
| O5 | [Dockerfile](../Dockerfile)<br>[pnpm-workspace.yaml](../pnpm-workspace.yaml)<br>[docker-compose.yml](../deploy/docker-compose.yml) | [SupplyChainTests](../server/tests/Inkpact.Api.Tests/Security/SupplyChainTests.cs): `Every_action_in_a_workflow_is_named_by_its_commit`<br>[SupplyChainTests](../server/tests/Inkpact.Api.Tests/Security/SupplyChainTests.cs): `Every_image_the_server_is_built_from_or_runs_beside_is_named_by_its_digest`<br>[SupplyChainTests](../server/tests/Inkpact.Api.Tests/Security/SupplyChainTests.cs): `No_npm_package_runs_a_script_when_it_is_installed_and_a_new_version_waits_a_day`<br>[UnraidTemplateTests](../server/tests/Inkpact.Api.Tests/Deploy/UnraidTemplateTests.cs): `Hardens_the_container_as_the_compose_file_does`<br>[UnraidTemplateTests](../server/tests/Inkpact.Api.Tests/Deploy/UnraidTemplateTests.cs): `Only_the_app_is_reachable_from_outside_and_not_the_database` |
| O6 | [PostgresTicketStore.cs](../server/src/Inkpact.Api/Auth/PostgresTicketStore.cs)<br>[PgDumpBackup.cs](../server/src/Inkpact.Data/Upgrade/PgDumpBackup.cs) | [AuthEndpointTests](../server/tests/Inkpact.Api.Tests/Auth/AuthEndpointTests.cs): `What_a_backup_holds_makes_no_session`<br>[PostgresTicketStoreTests](../server/tests/Inkpact.Api.Tests/Auth/PostgresTicketStoreTests.cs): `The_database_never_has_the_key_only_its_hash`<br>[LinkEndpointTests](../server/tests/Inkpact.Api.Tests/ShareLinks/LinkEndpointTests.cs): `Only_the_hashes_of_the_token_and_of_the_password_are_stored`<br>[PgDumpBackupTests](../server/tests/Inkpact.Api.Tests/Data/PgDumpBackupTests.cs): `Only_the_app_s_own_user_can_read_a_dump` |
