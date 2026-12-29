# Storage

Where the room goes, how to limit it, and why deleting something does not free it at once.

**Administration → Storage** shows the size of the database, the files and the backups, and how much each person has. Everyone sees their own under **Settings → Account → Your files**.

## When deleted things really go

Inkpact is careful with deleting, so that you can change your mind:

| What | Goes for good |
| --- | --- |
| A page in the trash | After 30 days, or at once with **Delete now** |
| A file that no page has any more | 30 days after that |
| A picture you took out of a page | When no version of the page has it any more, and then 30 days later |
| Old versions of pages | As set under [version history](history.md#how-long-versions-are-kept) |

So emptying the trash makes room on the disk about a month later. **Administration → Storage** says how much, and when. A backup made with **Back up now** can keep files for longer: remove it if you need the room.

Change the times with `Trash__RetentionDays` and `Attachments__KeepUnusedDays`. With `0`, nothing goes by itself.

## Limits

- **One file** may be 50 MB. `Attachments__MaxFileSize` changes that, in bytes. Your [proxy](https.md) has to allow it too.
- **All files of one person** have no limit until you set `Storage__QuotaPerPerson`, in bytes. For one person, choose **Limit on files** under **Administration → People**.

A limit counts the files in the workspaces that someone owns, whoever added them. At the limit new files are refused, and everything else goes on. Nothing is ever removed because of a limit.

## Files on another disk

Put a second volume on `/data/attachments`, in `docker-compose.yml`:

```yaml
    volumes:
      - inkpact-data:/data
      - /mnt/large-disk/inkpact:/data/attachments
```

The folder has to belong to user 1654: `chown -R 1654:1654 /mnt/large-disk/inkpact`. Do you have files already? Stop Inkpact and copy them there first. And check that your [backup](backup.md) has this folder in it.

## What is in the data folder

| Folder | What it is |
| --- | --- |
| `/data/attachments` | The files, each stored once, however many pages it is on. Their names are codes, so leave them as they are |
| `/data/backups` | The copies of the database |
| `/data/keys` | The keys that keep people signed in |
| `/data/imports` | A file from Joplin, while it is being imported. It needs as much room as that file |
