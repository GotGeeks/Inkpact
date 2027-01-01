# To-dos and reminders

Any page can be a to-do, with a day and a time. Inkpact lists them by when they are due, and reminds you on your phone, your computer or by mail.

![The to-dos of a workspace: overdue, today, upcoming and without a date](../screenshots/desktop-todos.webp)

## Make a to-do

- **A new one:** choose the **+** above the list of pages and then **To-do**. It goes into the folder that is selected. **New to-do** in the overview, **To-dos** in the sidebar, makes one too.
- **From a page you have:** choose the square beside its star, at the top of the page.

A to-do is a page like any other. It can have text, pictures and tags, and it stays in its folder.

![A to-do with its due date, and the button for a reminder](../screenshots/desktop-todo-page.webp)

Choose **Add due date** under the title if it has one, pick a day in the calendar and a time, and choose **Save**. Press the date to change it, or the cross in it to take it away. Tick the to-do when it is done: with the box in front of it in the sidebar, or the one in front of its title on its page. Its title opens the page. The sidebar shows the day it is due as well, in red when that has passed.

In the sidebar, a done to-do moves to **Completed**, at the bottom of its folder. It stays where it is for a moment first: press its box again and it does not go. Choose **Completed** to see them, and untick one to put it back in its old place. For a long shopping list, type a part of the title in the search field above the pages: it finds the ones under **Completed** too, and you untick them right there.

> [!TIP]
> For the small steps inside a page, such as a shopping list, use a checklist: type `[ ] ` and a space. Those lines are not in the list of to-dos.

## The list

**To-dos** in the sidebar shows those of the whole workspace: **Overdue**, **Today**, **Upcoming**, **No due date** and **Completed**. The number beside it counts what is overdue. With **All folders** you choose one folder.

## Reminders

A reminder comes at the due time. When you set a due date yourself, yours is on right away. For a to-do that someone else dated, choose the bell beside the date on its page. Everyone turns their own on and off.

### On your phone or computer

Go to **Settings → Reminders** and turn on **Show reminders on this device**. The browser asks whether Inkpact may send notifications: allow it. **Send a test notification** shows that it works.

- Do this on each device that you want reminders on.
- They come with Inkpact closed as well.
- **On an iPhone or iPad,** first [add Inkpact to the home screen](offline.md#install-it) and open it from there.
- The server has to use [HTTPS](https.md).

### By mail

Under **Settings → Reminders → Reminders by mail**, turn it on. This is for your account, so once is enough. You only see it when the server can [send mail](mail.md).

> [!NOTE]
> The mail has the title of the page in it, and a mail server on the way can read that. A notification is encrypted.

### When no reminder comes

- The to-do is done already, is in the trash, or has no time any more.
- The time was in the past when you set it.
- The server cannot reach the push services of the browsers. For whoever runs it: a firewall has to let it connect to `fcm.googleapis.com`, `updates.push.services.mozilla.com`, `web.push.apple.com` and `*.notify.windows.com`.
- You signed out on that device, or notifications are blocked in the browser or by the system. **Settings → Reminders** says so.
