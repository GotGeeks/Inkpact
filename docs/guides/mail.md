# Mail

Give Inkpact a mail account to send with, and people can choose a new password themselves, get their reminders by mail and change their address.

Inkpact only sends. It works without mail too: then you [set a new password](administration.md#a-forgotten-password) for whoever forgot theirs.

## What you need

A mail account that may send through a mail server (SMTP): the one of your provider, or a sending service. Many providers, such as Gmail, want an *app password* here instead of your own password. You make one in the settings of your mail account.

## Set it up

1. Put the password in `.env`:

   ```bash
   MAIL_PASSWORD='the password of the mail account'
   ```

2. In `docker-compose.yml`, remove the `#` in front of these lines and fill them in:

   ```yaml
         App__PublicUrl: https://notes.example.org
         Mail__Host: smtp.example.org
         Mail__Port: 587
         Mail__Security: starttls
         Mail__Username: inkpact@example.org
         Mail__Password: ${MAIL_PASSWORD:?Set MAIL_PASSWORD in .env}
         Mail__From: Inkpact <inkpact@example.org>
   ```

3. Run `docker compose up -d`.
4. Open **Administration** and choose **Send a test mail**. It goes to your own address, and the page says what is wrong if the mail server does not take it.

On Unraid, the same settings are in the template, under the advanced ones.

| Setting | What to fill in |
| --- | --- |
| `App__PublicUrl` | The address people open Inkpact at, with nothing after it. The links in a mail lead there |
| `Mail__Host` | The server for sending mail. Your provider calls it the SMTP or outgoing server |
| `Mail__Port`, `Mail__Security` | `587` with `starttls`, or `465` with `tls` |
| `Mail__Username`, `Mail__Password` | The login of the mail account |
| `Mail__From` | The sender. Your provider has to allow this address |

`App__PublicUrl`, `Mail__Host` and `Mail__From` go together, and so do the name and the password. With only some of them, Inkpact stops and its log says which one is missing.

> [!WARNING]
> `Mail__Security: none` sends everything readable for others on the way. Use it only for a mail server in your own network that asks for no password.

## What people get

- **A new password:** a link that works once, for an hour at most. One mail in five minutes, and five a day.
- **A message when their password or address was changed,** so that they notice when it was not them.
- **Reminders,** when they turn these on under **Settings → Reminders → Reminders by mail**. The title of the page is in the mail, and every mail server on the way can read it.

## When mail does not arrive

Look in the spam folder first. The administrator's page says when a mail did not go out, and the log has a line such as `Mail password_reset not sent: credentials`:

| In the log | What to look at |
| --- | --- |
| `unreachable`, `timeout` | `Mail__Host` and `Mail__Port`. Many home connections cannot send on port 25 |
| `no_encryption` | The port and `Mail__Security` do not belong together |
| `certificate` | `Mail__Host` is not the name in the certificate of the mail server. One that you signed yourself does not work |
| `credentials` | The user name or the password. Do you need an app password? |
| `sender_refused` | The provider does not send for the address in `Mail__From` |
| `recipient_refused` | The address does not exist, or the server sends to its own addresses only |
| `refused` | The mail server says no for now. Inkpact tries again after 1, 5 and 15 minutes |

A mail that lands in spam often misses the SPF and DKIM records of your domain. Your provider says how to add those.
