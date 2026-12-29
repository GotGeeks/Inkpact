# Administration

Whoever made the first account is the administrator. **Administration** in the account menu shows how the server is doing and who uses it.

![The people on a server, with buttons to sign out, limit, block or delete them](../screenshots/desktop-admin-people.webp)

A dot in the account menu means that something needs you: a backup that failed, a disk that gets full, or mail that does not go out. The top of the page says what.

> [!NOTE]
> The administrator does not see what people write. The page shows names, addresses and numbers, and the title of a page only if you could open that page anyway. But whoever runs the server can read its database. Tell the people you invite.

## Let people in

There is no open registration: everyone needs an invite. Make one in the workspace you want them in, under **Settings → Workspace → Invite someone**. [Working together](sharing.md#invite-someone) shows how. Each new person gets a private workspace as well.

Only you can invite someone who has no account yet. The owners of other workspaces can invite people who have one.

## Keep someone out

Under **Administration → People**:

| Button | What it does |
| --- | --- |
| Sign out everywhere | Ends their sessions. They can sign in again |
| Block | They are out within seconds and cannot sign in in any way. Their links and invites stop. Their notes stay |
| Unblock | Gives everything back |
| Delete | Removes the account for good |

Blocking is the safe choice: you can undo it. Someone you removed at your [identity provider](single-sign-on.md) stays signed in here, so block them as well.

## Delete an account

**Delete** first says what goes, in numbers:

- Workspaces that nobody else is in go, with everything in them.
- Workspaces with others in them stay. The editor who has been in it the longest becomes the owner.
- What they wrote in those stays, without their name.

There is no way back, except [a backup](backup.md). People can also delete [their own account](account.md#delete-your-account). Yours, the administrator's, cannot be deleted.

## A forgotten password

With [mail](mail.md) set up, people choose **Forgot your password?** themselves. Or you choose **Mail a link for a new password** beside their name. You never see the link.

Without mail, set a new one on the server:

```bash
docker compose exec app dotnet Inkpact.Api.dll reset-password noor@example.com
```

It asks for the new password twice. Add `--generate` and it makes one and shows it. The person is signed out everywhere, and can sign in right away with the new one.

On Unraid, open the console of the container and type the part from `dotnet`.

This works for your own account too, so you can never lock yourself out for good.

## How much room everything takes

**Administration → Storage** shows the size of the database, the files and the backups, what is free on the disk, and how much each person has.

![The storage page: database, files, backups and free room, and a list by person](../screenshots/desktop-admin-storage.webp)

**Limit on files** under **People** gives one person a limit of their own. [Storage](storage.md) says how to set one for everyone, and how to make room.

## Who did what

**Administration → Security log** lists who signed in and from where, what failed, who was invited, what was shared, and who made an export. Choose a person or a kind of event to see only that. It goes back a year.

![The security log, with an invite, a share link and a shared page](../screenshots/desktop-admin-log.webp)
