# Texts in the Configuration Tool

How visible texts are written: in the Configuration Tool, in the emails and reports the service
sends, in the installer and in the help. The look of the tool is described in
[configtool-ui.md](configtool-ui.md). `TextLintTests` checks the glossary and the lengths
automatically.

## Who reads it

An administrator who runs a mail relay beside many other duties. They know SMTP, TLS, IP
addresses and Microsoft 365, and may read protocol terms such as STARTTLS, CIDR, SendAs or a
`550` reply. They do not know how GraphMailer is built, and should not have to.

## Rules

1. **The reader comes first.** Say what a setting does for them, not how it works inside.
2. **Headings and sidebar entries** name the thing, clearly and without a second meaning.
3. **Buttons** are a verb and its object: *Add listener*, *Create backup*. End with `…` when the
   button opens a dialog that still asks for something.
4. **Dialog titles** follow one pattern: *Add listener*, *Edit listener*.
5. **Confirmations** are real questions in the title. The detail says what happens. The buttons
   repeat the verb (*Discard* / *Cancel*, `MessageLabels`), never Yes and No.
6. **Card descriptions and intros** are one sentence, two at most. One example is allowed.
7. **Messages**: the title says what happened, the text gives the detail and what to do next.
8. **Nothing internal**: no file or class names, registry paths, schema versions, exception names
   or unexplained error codes. Where a path helps the reader find something, it may be named.
9. **No justification** of why something was built this way.
10. **Every text fits its place** at the smallest window size (960 × 680). See the limits below.
11. **Sense before brevity.** A text that is short but wrong is worse than one over the limit;
    such a text goes on the exception list of the test with its reason.

## Language and punctuation

- English, British spelling (*organisation*, *licence*, *recognised*).
- Sentence case everywhere: sidebar, headings, dialog titles, column headers, tiles. Mode names
  are capitalised: Audit, Enforce, Off.
- No dash as sentence punctuation; use a period, colon or comma. A lone `—` stands for an empty
  value. `…` is the single character. No arrows in sentences.
- No *please*, no *successfully*, no capitals for emphasis, no `(s)` plurals (use `Plural.Of`).
- *for example* instead of *e.g.*; example addresses use `contoso.com`.
- Dates and times read `yyyy-MM-dd HH:mm`. Units: KB, MB, GB. A unit belongs in the card header:
  *Idle timeout (seconds)*.
- The reader is addressed as *you*; GraphMailer is named, not *we*.

## Glossary

| Write | Not | Note |
|---|---|---|
| GraphMailer | Graph Mailer | Product name |
| Configuration Tool | ConfigTool, Config Tool | |
| mail | | The flow, uncountable: *mail reception*, *sent mail* |
| message, messages | mails | Single items |
| email | e-mail, mail | What GraphMailer sends to people; *email address* |
| allowed, blocked | whitelist, blacklist, allow-list | Lists and addresses |
| reject | refuse, bounce | What happens during the SMTP session |
| discard | drop | A rule accepts a message and throws it away |
| non-delivery report | NDR, bounce | |
| sign in, sign-in, signed in | log in, auth, authentication | Also *sign-in method* |
| this server | this machine, this computer | But *computer store* for certificates |
| folder | directory | *Directory* only for the tenant directory |
| IP address or range | IP/CIDR | |
| tenant ID, client ID, installation ID | Id, id | |
| listener | port, endpoint | One port GraphMailer accepts mail on |
| unencrypted | plain, plaintext | For a listener or connection |
| automatic setup | wizard | The Entra ID setup |
| statistics | metrics database | In sentences; the page is called Metrics |

Sidebar: Status, Recommendations, Mail reception (Listeners, Certificate, SMTP users, IP filtering), Senders
and content (Sender lists, Recipient lists, Sender validation, Malware scan,
Message rules), Delivery (Graph API, Sender routing, Mail queue), Operations (Monitoring,
Notifications, Backup & restore), Activity (Messages, Logs, Metrics), About.

## Lengths

Characters as the reader sees them. The test reads them from the XAML.

| Kind | Most |
|---|---|
| Sidebar entry | 18 |
| Column header | 22 |
| Button, tab, tile title | 30 |
| Menu item, tile caption | 36 |
| Option, field name, heading | 45 |
| Placeholder | 48 |
| Card header, dialog title | 55 |
| Message title | 60 |
| Tooltip | 120 |
| Card description | 130 |
| Message text | 160 |
| Explanation in a dialog | 220 |

## Not changed by a text review

- Texts another part reads: the health check lines that `HealthSummary` takes apart.
- The subject lines of the notification emails follow these rules since 1.7.2. Inbox rules may
  match them, so change one only with a changelog entry that names the old and the new subject.
- The log files, SMTP replies and the generated PowerShell scripts.
- Keys, placeholders and shortcuts.

## When a text changes

Change it in every place that shows it: the view, `SettingsIndex` for the title-bar search,
`tools/UiSnapshots/Catalog.cs` for message dialogs, the test that expects it and the help page.
