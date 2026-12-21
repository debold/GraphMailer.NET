using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using GraphMailer.ConfigTool.Data;
using GraphMailer.ConfigTool;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Services;
using GraphMailer.ConfigTool.Views;
using GraphMailer.Service.Infrastructure;

namespace GraphMailer.UiSnapshots;

/// <summary>
/// Every screen of the ConfigTool the comparison should show. The ids pair the before and after
/// images, so keep an id stable when a scene is reworked; add a scene whenever the tool gains a
/// page, dialog or message.
/// </summary>
internal static class Catalog
{
    private const string Pages = "Seiten";
    private const string Dialogs = "Dialoge";
    private const string Messages = "Meldungen";

    public static IEnumerable<Scene> All()
    {
        // ── Pages (sidebar order) ─────────────────────────────────────────────
        yield return Page("Status", "status", "Status", 2500, StatusExtras);
        yield return Page("Recommendations", "recommendations", "Recommendations");
        yield return Page("SmtpListeners", "servers-tls", "Mail reception: Listeners, Certificate", 900, SmtpSubPages);
        yield return Page("AccessUsers", "access-control", "SMTP users, sender lists, validation, routing", 900, AccessSubPages);
        yield return Page("IpFiltering", "ip-filtering", "IP Filtering");
        yield return Page("MalwareScan", "malware-scan", "Malware Scan");
        yield return Page("MessageRules", "message-rules", "Message Rules");
        yield return Page("GraphApi", "graph-api", "Graph API");
        yield return Page("Queue", "mail-queue", "Mail Queue");
        yield return Page("Monitoring", "monitoring", "Monitoring");
        yield return Page("Notifications", "notifications", "Notifications");
        yield return Page("Backup", "backup", "Backup & Restore");
        yield return Page("Metrics", "metrics", "Metrics", 3000);
        yield return Page("Messages", "messages", "Messages", 3000, MessageDetails);
        yield return Page("Logs", "logs", "Logs", 2500, LogDetails);
        yield return Page("About", "about", "About");
        yield return new Scene("seiten/search", Pages, "Suche in der Titelleiste", SearchScene);

        // ── Dialogs ───────────────────────────────────────────────────────────
        const string senderHint = "One address: user@contoso.com\nEvery address of a domain: @contoso.com";
        yield return Dialog("pattern", "Absender/Empfänger-Muster", (ctx, s) =>
        {
            ctx.CaptureDialog(s, new PatternDialog("Add sender", senderHint, "", _ => null), "add", "Hinzufügen");
            ctx.CaptureDialog(s, new PatternDialog("Edit sender", senderHint, "@contoso.de", _ => null), "edit", "Bearbeiten");
            ctx.CaptureDialog(s, new PatternDialog("Add sender", senderHint, "", v => v.Contains('@') ? null : "contoso is not a valid address or domain.\nEnter one address (user@contoso.com) or a whole domain (@contoso.com)."),
                "invalid", "Ungültige Eingabe", d => { TypeInto(d, "contoso"); ClickDefault(d); });
        });
        yield return Dialog("ip-entry", "IP-Eintrag", (ctx, s) =>
        {
            const string desc = "While the allowed list has entries, only these addresses may connect.";
            ctx.CaptureDialog(s, new IpEntryDialog("Allow address", desc), "add", "Hinzufügen");
            ctx.CaptureDialog(s, new IpEntryDialog("Edit blocked address", "Connections from blocked addresses are always rejected.", "203.0.113.0/24", "Scanner aus dem Internet"), "edit", "Bearbeiten");
            ctx.CaptureDialog(s, new IpEntryDialog("Allow address", desc), "invalid", "Ungültige Eingabe",
                d => { TypeInto(d, "10.0.0.300"); ClickDefault(d); });
        });
        yield return Dialog("listener", "SMTP-Listener", (ctx, s) =>
        {
            ctx.CaptureDialog(s, new ListenerDialog(), "add", "Hinzufügen");
            ctx.CaptureDialog(s, new ListenerDialog(new ListenerRow { Enabled = true, Description = "Submission", Port = 587, TlsMode = "STARTTLS (required)", AuthMode = "Required" }), "edit", "Bearbeiten");
            ctx.CaptureDialog(s, new ListenerDialog(new ListenerRow { Enabled = true, Description = "Zweiter Listener", Port = 25, TlsMode = "None", AuthMode = "None" },
                p => p == 25 ? "Port 25 is already used by another listener." : null), "invalid", "Port belegt", ClickDefault);
        });
        yield return Dialog("user", "SMTP-Benutzer", (ctx, s) =>
        {
            ctx.CaptureDialog(s, new UserDialog(), "add", "Hinzufügen");
            ctx.CaptureDialog(s, new UserDialog(new UserRow { Enabled = true, Username = "erp-app", DisplayName = "ERP-System", FromRestrictions = ["erp@contoso.de"] }), "edit", "Bearbeiten");
            ctx.CaptureDialog(s, new UserDialog(), "invalid", "Ohne Eingaben bestätigt", ClickDefault);
        });
        yield return Dialog("password", "Passwort setzen", (ctx, s) =>
        {
            ctx.CaptureDialog(s, new PasswordDialog("erp-app"));
            ctx.CaptureDialog(s, new PasswordDialog("erp-app"), "mismatch", "Passwörter verschieden", d =>
            {
                var boxes = Visuals.Descendants<PasswordBox>(d).ToList();
                if (boxes.Count > 0) boxes[0].Password = "Sommer2026!";
                if (boxes.Count > 1) boxes[1].Password = "Sommer2025!";
                ClickDefault(d);
            });
        });
        yield return Dialog("password-prompt", "Backup-Passwort abfragen", (ctx, s) =>
            ctx.CaptureDialog(s, new PasswordPromptDialog("Restore backup", "Enter the backup password for:\ngraphmailer-2026-12-11-0300.gmbak")));
        yield return Dialog("sender-route", "Absender-Route", (ctx, s) =>
        {
            ctx.CaptureDialog(s, new SenderRouteDialog("Add route", "", "", (_, _) => null), "add", "Hinzufügen");
            ctx.CaptureDialog(s, new SenderRouteDialog("Edit route", "@fabrikam.com", "fabrikam-relay@contoso.de", (_, _) => null), "edit", "Bearbeiten");
        });
        yield return Dialog("rule", "Nachrichtenregel", (ctx, s) =>
        {
            var rules = DemoData.BuildConfig(AppPaths.BaseDir).MessageRules.Rules;
            ctx.CaptureDialog(s, new RuleDialog(), "add", "Neu");
            ctx.CaptureDialog(s, new RuleDialog(rules[0]), "edit", "Bearbeiten (Enforce)");
            ctx.CaptureDialog(s, new RuleDialog(rules[2]), "edit-audit", "Bearbeiten (Audit, mehrere Bedingungen)");
        });
        yield return Dialog("rule-condition", "Regel-Bedingung", (ctx, s) =>
        {
            var rules = DemoData.BuildConfig(AppPaths.BaseDir).MessageRules.Rules;
            ctx.CaptureDialog(s, new RuleConditionDialog(), "add", "Neu");
            ctx.CaptureDialog(s, new RuleConditionDialog(rules[0].Conditions[0]), "edit", "Bearbeiten");
        });
        yield return Dialog("rule-action", "Regel-Aktion", (ctx, s) =>
        {
            var rules = DemoData.BuildConfig(AppPaths.BaseDir).MessageRules.Rules;
            ctx.CaptureDialog(s, new RuleActionDialog(), "add", "Neu");
            ctx.CaptureDialog(s, new RuleActionDialog(rules[1].Actions[0]), "edit", "Bearbeiten (Reject)");
        });
        yield return Dialog("rule-tester", "Regel-Tester", (ctx, s) =>
        {
            var section = DemoData.BuildConfig(AppPaths.BaseDir).MessageRules;
            ctx.CaptureDialog(s, new RuleTesterWindow(() => section, () => [25, 587]), settleMs: 1000, prepare: null);
            CaptureTabs(ctx, s, () => new RuleTesterWindow(() => section, () => [25, 587]));
        });
        yield return Dialog("sendas-script", "SendAs-Skript", (ctx, s) =>
            ctx.CaptureDialog(s, new SendAsScriptDialog("relay@contoso.de", "1.6.2.1160", () => DemoData.BuildConfig(AppPaths.BaseDir)), settleMs: 1000));
        yield return Dialog("sender-directory", "Absender-Verzeichnis", (ctx, s) =>
            ctx.CaptureDialog(s, new SenderDirectoryWindow(), settleMs: 1000));
        yield return Dialog("entra-setup", "Entra-Einrichtung (Assistent)", (ctx, s) =>
        {
            // The wizard does not run here: each variant puts the steps into a state by hand.
            static EntraSetupProgressWindow Wizard(Action<IReadOnlyList<SetupStepViewModel>> set)
            {
                var w = new EntraSetupProgressWindow("GraphMailer Relay") { StartOnLoad = false };
                set(w.Steps);
                return w;
            }
            ctx.CaptureDialog(s, Wizard(_ => { }), note: "Ausgangszustand vor der Anmeldung.");
            ctx.CaptureDialog(s, Wizard(st =>
            {
                st[0].State = SetupStepState.Running;
                st[0].Detail = "A browser window opened. Sign in there with an administrator account.";
                st[0].Countdown = "Waiting for sign-in · 4:32 left";
                st[0].LoginUrl = "https://login.microsoftonline.com/organizations/oauth2/v2.0/authorize?client_id=…";
            }), "sign-in", "Anmeldung läuft");
            ctx.CaptureDialog(s, Wizard(st =>
            {
                st[0].State = SetupStepState.Done; st[0].Detail = "Signed in as admin@contoso.onmicrosoft.com";
                st[1].State = SetupStepState.Done; st[1].Detail = "Found \"GraphMailer Relay\", reusing it";
                st[2].State = SetupStepState.Running;
                st[2].DecisionText = "An existing certificate is still valid for 312 days:\nCN=GraphMailer Relay\nThumbprint: 3F2A…9C1D\n\nKeep the existing certificate, or create a new one?";
                st[2].DecisionPending = true;
            }), "certificate", "Zertifikat behalten oder ersetzen");
            ctx.CaptureDialog(s, Wizard(st =>
            {
                foreach (var step in st) { step.State = SetupStepState.Done; }
                st[0].Detail = "Signed in as admin@contoso.onmicrosoft.com";
                st[2].State = SetupStepState.Skipped; st[2].Detail = "Kept the existing certificate";
                st[5].Detail = "Mail.Send, Mail.ReadWrite, User.Read.All, Group.Read.All, Domain.Read.All";
            }), "done", "Fertig", prepare: w => ((EntraSetupProgressWindow)w).ShowFinished("Setup completed.", isError: false));
            ctx.CaptureDialog(s, Wizard(st =>
            {
                st[0].State = SetupStepState.Done; st[0].Detail = "Signed in as user@contoso.onmicrosoft.com";
                st[1].State = SetupStepState.Done;
                st[2].State = SetupStepState.Done;
                st[3].State = SetupStepState.Error;
                st[3].Detail = "Insufficient privileges to complete the operation. Sign in with Application Administrator or Global Administrator.";
            }), "error", "Fehler", prepare: w => ((EntraSetupProgressWindow)w).ShowFinished("Insufficient privileges to complete the operation.", isError: true));
        });
        yield return Dialog("migration-info", "Konfiguration migriert", (ctx, s) =>
            ctx.CaptureDialog(s, new MigrationInfoDialog(4, 5, @"C:\ProgramData\GraphMailer\config\graphmailer.json.v4.bak")));

        // ── Message boxes ─────────────────────────────────────────────────────
        // Text as the ConfigTool shows it; variable parts filled with typical values.
        var I = MessageBoxImage.Information;
        var W = MessageBoxImage.Warning;
        var E = MessageBoxImage.Error;
        var Q = MessageBoxImage.Question;
        var OK = MessageBoxButton.OK;

        yield return Box("start/already-running", "Start: Tool läuft bereits", "The GraphMailer Configuration Tool is already open.", "GraphMailer Configuration Tool", OK, I);
        yield return Box("start/keyring", "Start: Schlüsselbund nicht erreichbar",
            "The Configuration Tool cannot reach the key that protects stored passwords and secrets, so it closes now.\n\nStart it as administrator.",
            "Passwords and secrets cannot be read", OK, E);
        yield return Box("start/crash", "Unerwarteter Fehler",
            "Sequence contains no elements\n\nThe details are in:\nC:\\ProgramData\\GraphMailer\\logs\\configtool-crash.log",
            "Something went wrong", OK, E);
        yield return Box("start/newer-config", "Start: Konfiguration aus neuerer Version",
            "A newer version of GraphMailer saved this configuration. It is shown, but cannot be saved here, so no setting is lost.\n\nInstall that version again to make changes.",
            "Configuration is from a newer version", OK, W);
        yield return Box("start/config-unreadable", "Start: Konfiguration nicht lesbar",
            "The default settings are shown instead.\n\n'}' is invalid after a value. Expected either ',', '}', or ']'. LineNumber: 41 | BytePositionInLine: 3.",
            "Configuration file could not be read", OK, W);
        yield return Box("start/undecryptable", "Start: Werte nicht entschlüsselbar",
            "These stored values could not be read and are shown empty:\n\n  • GraphApi.ClientSecret\n  • Users[0].Password\n\nEnter them again and save. This usually happens after the configuration was restored on another server.",
            "Some passwords or secrets could not be read", OK, W);
        yield return Box("save/newer-config", "Speichern: Konfiguration aus neuerer Version",
            "A newer version of GraphMailer saved this configuration. Saving it here could lose its settings.\n\nInstall that version again to make changes.", "Not saved", OK, W);
        yield return Box("save/invalid-fields", "Speichern: ungültige Felder",
            "Some fields have invalid values. They are marked in red.\nCorrect them, then save again.", "Not saved", OK, W);
        yield return Box("save/backup-invalid", "Speichern: Backup-Seite ungültig",
            "The Backup & restore page has invalid settings. They are marked in red there.\nCorrect them, then save again.", "Not saved", OK, W);
        yield return Box("save/malware-invalid", "Speichern: Malware-Seite ungültig",
            "The Malware scan page has a value outside its allowed range. It is marked in red there.\nCorrect it, then save again.", "Not saved", OK, W);
        yield return Box("save/rules-invalid", "Speichern: Regel-Seite ungültig",
            "The Message rules page has a value outside its allowed range. It is marked in red there.\nCorrect it, then save again.", "Not saved", OK, W);
        yield return Box("save/sender-missing", "Speichern: Absenderadresse fehlt",
            "A sender address is needed. Without one the service cannot send: emailed backups.\n\nSet the sender address on the Notifications page, or switch these features off.", "Not saved", OK, W);
        yield return Box("save/failed", "Speichern fehlgeschlagen",
            "UnauthorizedAccessException: Access to the path 'C:\\ProgramData\\GraphMailer\\config\\graphmailer.json' is denied.\n\nThe details are in:\nC:\\ProgramData\\GraphMailer\\logs\\configtool-20261212.log",
            "Configuration could not be saved", OK, E);
        yield return Box("save/discard", "Änderungen verwerfen", "Every change since the last save is lost.", "Discard the changes?",
            MessageBoxButton.YesNo, Q, new MessageLabels("Discard", "Cancel"));
        yield return Box("save/unsaved-on-close", "Schließen mit ungespeicherten Änderungen",
            "Changes you do not save are lost.", "Save the changes before closing?", MessageBoxButton.YesNoCancel, W,
            new MessageLabels("Save", "Don't save"));
        yield return Box("recommendations/save-failed", "Empfehlung ausblenden fehlgeschlagen",
            "IOException: The process cannot access the file because it is being used by another process.\n\nYour choice applies for now and is stored with the next save.",
            "Choice could not be saved", OK, W);
        yield return Box("help/missing", "Hilfe nicht gefunden",
            "The help is installed together with GraphMailer. It is also in the Start menu under GraphMailer Help.",
            "Help not found", OK, I);
        yield return Box("help/failed", "Hilfe lässt sich nicht öffnen", "The system cannot find the file specified.", "Help could not be opened", OK, W);
        yield return Box("status/uninstall", "Dienst deinstallieren",
            "The GraphMailer service is stopped and removed. No mail is received until it is installed again.",
            "Uninstall the Windows service?", MessageBoxButton.YesNo, W, new MessageLabels("Uninstall", "Cancel"));
        yield return Box("smtp/cert-created", "Zertifikat erstellt",
            "The certificate CN=relay.contoso.local is now in the computer store, and the applications on this server trust it.\n\nAs LocalSystem the GraphMailer service can use it right away. Under another account, give that account read access to the private key: in certlm.msc, right-click the certificate, then All Tasks and Manage Private Keys.",
            "Certificate created", OK, I);
        yield return Box("smtp/cert-failed", "Zertifikat fehlgeschlagen", "Access is denied.", "The certificate could not be created", OK, E);
        yield return Box("access/relay-missing", "SendAs-Skript: Relay-Postfach fehlt",
            "Enter the relay mailbox first. The script grants SendAs to that mailbox.", "Relay mailbox missing", OK, I);
        yield return Box("rules/duplicate-none", "Regel duplizieren ohne Auswahl", "Select the rule to duplicate first.", "Duplicate rule", OK, I);
        yield return Box("rules/tester-load-failed", "Regel-Tester: Datei nicht lesbar",
            "The file could not be read as a mail message.\nUnexpected end of stream.", "Load message", OK, W);
        yield return Box("rules/tester-meta-only", "Regel-Tester: nur Metadaten",
            "The file could not be read, and no message file was found next to it.", "Message could not be loaded", OK, W);
        yield return Box("backup/restore-confirm", "Backup wiederherstellen",
            "The backup replaces every current setting.\n\nBackup created: 2026-12-11 03:00\nCreated on: SRV-RELAY01",
            "Replace the current configuration?", MessageBoxButton.YesNo, W, new MessageLabels("Restore", "Cancel"));
        yield return Box("messages/retry-confirm", "Zustellung wiederholen: Rückfrage",
            "The service tries to deliver them again within a few seconds, with the full retry period. Do this once the cause of the failure is fixed.\n\nThe sender has already received a non-delivery report. If the delivery works now, the recipients get the message anyway. If it fails again, the sender gets another report.",
            "Send 3 failed messages back to the queue?", MessageBoxButton.YesNo, Q, new MessageLabels("Retry delivery", "Cancel"));
        yield return Box("messages/retry-partial", "Zustellung wiederholen: teilweise",
            "2 messages went back to the queue. This one stayed where it was:\n\nRechnung RE-2026-10291: its details could not be read (Unexpected end of file).",
            "Not every message could be retried", OK, W);
        yield return Box("messages/retry-failed", "Zustellung wiederholen: Fehler",
            "Access to the path 'C:\\ProgramData\\GraphMailer\\mail\\queue' is denied.",
            "The messages could not be sent back to the queue", OK, E);
        yield return Box("status/account-confirm", "Dienstkonto ändern: Rückfrage",
            "The service will be stopped, set to run as LocalSystem and started again. Mail reception is interrupted for about half a minute.\n\nLocalSystem has full control over this server.",
            "Change the service account?", MessageBoxButton.OKCancel, W, new MessageLabels("Change account"));
        yield return Box("graph/sender-validation", "Automatische Einrichtung: Absenderprüfung anbieten",
            "With sender validation, mail is accepted only from sender addresses that exist in your Microsoft 365 tenant. Every other sender is rejected with 550. A device that sends from an address without a mailbox, group or alias then no longer gets mail through.\n\nThe setup then also lets the app read the users and domains of the tenant. It takes effect when you save, and you can change it any time on the Sender validation page.",
            "Turn on sender validation?", MessageBoxButton.YesNo, Q, new MessageLabels("Turn on", "Not now"));
        yield return Box("smtp/firewall-confirm", "Firewall-Regel einschränken: Rückfrage",
            "The rule will apply to domain and private networks only.\n\nIf Windows classifies this server's network as public, devices can no longer reach the listeners afterwards. Check with Get-NetConnectionProfile in PowerShell which profile is active.\n\nThe change takes effect immediately and is kept by later updates.",
            "Limit the firewall rule?", MessageBoxButton.OKCancel, W, new MessageLabels("Limit rule"));
    }

    /// <summary>Title-bar search: suggestions, no results, and a chosen setting highlighted.</summary>
    private static void SearchScene(SceneContext ctx, Scene s)
    {
        ctx.Navigate("Status");
        var main = ctx.Main;
        var box = (TextBox)main.FindName("SearchBox");
        var popup = (System.Windows.Controls.Primitives.Popup)main.FindName("SearchPopup");

        void Type(string text)
        {
            box.Text = text;
            popup.IsOpen = true;   // the box has no keyboard focus in the renderer
            ctx.Pump(400);
        }

        Type("timeout");
        ctx.CaptureMainWithPopups(s, "suggestions", "Vorschläge beim Tippen (\"timeout\")");
        Type("retention");
        ctx.CaptureMainWithPopups(s, "suggestions-2", "Vorschläge (\"retention\")");
        Type("xyz");
        ctx.CaptureMainWithPopups(s, "no-results", "Keine Treffer");

        // Choose a setting on a collapsed part of a page: the page opens, the group expands,
        // the card scrolls to the top and is tinted for a moment.
        Type("backups to keep");
        var results = (ListBox)main.FindName("SearchResults");
        if (results.Items.Count > 0)
        {
            typeof(MainWindow).GetMethod("OpenSearchResult",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(main, [results.Items[0]]);
            ctx.Pump(300);
            ctx.CaptureMain(s, "revealed", "Auswahl: Seite geöffnet, Einstellung hervorgehoben");
        }
        box.Text = "";
        popup.IsOpen = false;
        ctx.Pump(200);
    }

    // ── Builders ──────────────────────────────────────────────────────────────

    private static Scene Page(string nav, string id, string title, int settleMs = 900,
        Action<SceneContext, Scene>? extra = null)
        => new($"seiten/{id}", Pages, title, (ctx, s) =>
        {
            ctx.Navigate(nav, settleMs);
            ctx.CaptureMain(s, "window", "Fenster");
            ctx.CaptureMainFull(s);

            // Every tab of the page, each as the operator sees it after clicking it
            if (Visuals.Descendants<TabControl>(ctx.CurrentPage).FirstOrDefault() is { } tabs)
            {
                for (var i = 1; i < tabs.Items.Count; i++)
                {
                    tabs.SelectedIndex = i;
                    ctx.Pump(1500);
                    var header = (tabs.Items[i] as TabItem)?.Header?.ToString() ?? $"Tab {i + 1}";
                    ctx.CaptureMain(s, $"tab-{i}", $"Tab: {header}");
                    ctx.CaptureMainFull(s, $"tab-{i}-full", $"Tab: {header} (ganze Seite)");
                }
                tabs.SelectedIndex = 0;
                ctx.Pump(500);
            }

            // Collapsed sections (e.g. Graph API › Manual Configuration) opened up
            var collapsed = Visuals.Descendants<Expander>(ctx.CurrentPage).Where(e => !e.IsExpanded && e.IsVisible).ToList();
            if (collapsed.Count > 0)
            {
                foreach (var e in collapsed) e.IsExpanded = true;
                ctx.Pump(600);
                ctx.CaptureMainFull(s, "expanded", "Alle Bereiche aufgeklappt", fallbackToWindow: true);
                foreach (var e in collapsed) e.IsExpanded = false;
                ctx.Pump(300);
            }

            extra?.Invoke(ctx, s);
        });

    /// <summary>
    /// Status page: the window with the navigation collapsed, and the page with the service
    /// feedback bar open and the "checks passed" list unfolded.
    /// </summary>
    private static void StatusExtras(SceneContext ctx, Scene s)
    {
        ctx.Main.SetNavCollapsed(true);
        ctx.Pump(400);
        ctx.CaptureMain(s, "nav-collapsed", "Navigation eingeklappt");
        ctx.Main.SetNavCollapsed(false);
        ctx.Pump(300);

        if (ctx.CurrentPage is not StatusPage page) return;
        page.SvcFeedback.Show(GraphMailer.ConfigTool.Controls.Severity.Critical, "Start failed.",
            "The service did not reach RUNNING within 30 seconds. See the Logs page for details.");
        page.HealthPassed.IsExpanded = true;
        ctx.Pump(400);
        ctx.CaptureMainFull(s, "infobars", "Meldungsleiste + Prüfungen aufgeklappt", fallbackToWindow: true);
        page.SvcFeedback.IsOpen = false;
        page.HealthPassed.IsExpanded = false;
        ctx.Pump(200);
    }

    /// <summary>Servers &amp; TLS: the scene opens on "Listeners"; this adds the certificate sub-page.</summary>
    private static void SmtpSubPages(SceneContext ctx, Scene s)
    {
        ctx.Navigate("SmtpCertificate");
        ctx.CaptureMain(s, "certificate", "Certificate");
    }

    /// <summary>
    /// Access Control: since the redesign one sub-page per topic. The scene opens on "SMTP users";
    /// this adds the other four, and the collapsed pane, which marks the group of the open sub-page.
    /// </summary>
    private static void AccessSubPages(SceneContext ctx, Scene s)
    {
        (string Nav, string Id, string Label)[] subPages =
        [
            ("AccessSenders", "senders", "Sender lists"),
            ("AccessRecipients", "recipients", "Recipient lists"),
            ("AccessValidation", "validation", "Sender validation"),
            ("AccessRouting", "routing", "Sender routing"),
        ];
        foreach (var (nav, id, label) in subPages)
        {
            ctx.Navigate(nav);
            ctx.CaptureMain(s, id, label);
            ctx.CaptureMainFull(s, $"{id}-full", $"{label} (ganze Seite)");
        }

        // the (i) next to "Routing": the summary popup (TeachingTip stand-in)
        ctx.Navigate("AccessRouting");
        if (Visuals.Descendants<InfoTip>(ctx.CurrentPage).FirstOrDefault() is { } tip)
        {
            tip.IsOpen = true;
            ctx.Pump(500);
            ctx.CaptureMainWithPopups(s, "routing-info", "Sender routing: Info-Popup geöffnet");
            tip.IsOpen = false;
            ctx.Pump(200);
        }

        ctx.Main.SetNavCollapsed(true);
        ctx.Pump(400);
        ctx.CaptureMain(s, "nav-collapsed", "Navigation eingeklappt (Gruppe markiert)");
        ctx.Main.SetNavCollapsed(false);
        ctx.Pump(300);
    }

    /// <summary>Messages page: the detail pane for a failed, a late and a normal message.</summary>
    private static void MessageDetails(SceneContext ctx, Scene s)
    {
        var grid = Visuals.Descendants<DataGrid>(ctx.CurrentPage).FirstOrDefault();
        if (grid is null) return;
        foreach (var (pick, variantId, variant) in new (Func<MessageRow, bool>, string, string)[]
                 {
                     (r => r.Status == "sent" && !r.IsSentLate, "detail-sent", "Detail: zugestellt"),
                     (r => r.IsSentLate, "detail-late", "Detail: verspätet zugestellt"),
                     (r => r.Status == "failed", "detail-failed", "Detail: fehlgeschlagen"),
                     (r => r.Status == "rejected", "detail-rejected", "Detail: abgewiesen"),
                 })
        {
            // re-read every time: the page refreshes its list and replaces the row objects
            var row = grid.Items.OfType<MessageRow>().FirstOrDefault(pick);
            if (row is null) continue;
            grid.SelectedItem = row;
            grid.ScrollIntoView(row);
            ctx.Pump(1200);
            if (grid.SelectedItem is MessageRow shown && shown.MessageId != row.MessageId)
                Console.WriteLine($"    selection moved to {shown.MessageId}");
            ctx.CaptureMain(s, variantId, variant);
        }

        // The search field with text in it (clear button) and the filtered list.
        grid.UnselectAll();
        var search = Visuals.Descendants<GraphMailer.ConfigTool.Controls.SearchField>(ctx.CurrentPage).FirstOrDefault();
        if (search is null) return;
        search.Text = "Rechnung";
        ctx.Pump(1500);
        ctx.CaptureMain(s, "search", "Suche");
        search.Text = "";
        ctx.Pump(800);
    }

    /// <summary>Logs page: the details pane for an error and for a warning.</summary>
    private static void LogDetails(SceneContext ctx, Scene s)
    {
        var grid = Visuals.Descendants<DataGrid>(ctx.CurrentPage).FirstOrDefault();
        if (grid is null) return;
        foreach (var (level, variantId, variant) in new[]
                 {
                     ("Error", "detail-error", "Detail: Fehler"),
                     ("Warning", "detail-warning", "Detail: Warnung"),
                 })
        {
            var entry = grid.Items.OfType<LogEntry>().FirstOrDefault(e => e.Level == level);
            if (entry is null) continue;
            grid.SelectedItem = entry;
            grid.ScrollIntoView(entry);
            ctx.Pump(800);
            ctx.CaptureMain(s, variantId, variant);
        }
        grid.UnselectAll();
        ctx.Pump(300);
    }

    private static Scene Dialog(string id, string title, Action<SceneContext, Scene> run)
        => new($"dialoge/{id}", Dialogs, title, run);

    private static Scene Box(string id, string title, string text, string caption, MessageBoxButton buttons, MessageBoxImage icon,
        MessageLabels? labels = null)
        => new($"meldungen/{id}", Messages, title, (ctx, s) =>
            ctx.CaptureDialog(s, GraphMailer.ConfigTool.Helpers.AppMessage.Create(null, text, caption, buttons, icon, labels: labels)));

    /// <summary>For a window with tabs: one image per further tab.</summary>
    private static void CaptureTabs(SceneContext ctx, Scene s, Func<Window> factory)
    {
        var probe = factory();
        var count = 0;
        var headers = new List<string>();
        ctx.CaptureDialog(s, probe, "tabs-probe", "", d =>
        {
            if (Visuals.Descendants<TabControl>(d).FirstOrDefault() is { } t)
            {
                count = t.Items.Count;
                headers = t.Items.OfType<TabItem>().Select(i => i.Header?.ToString() ?? "").ToList();
            }
        }, dryRun: true);

        for (var i = 1; i < count; i++)
        {
            var index = i;
            ctx.CaptureDialog(s, factory(), $"tab-{i}", $"Tab: {headers.ElementAtOrDefault(i)}", d =>
            {
                if (Visuals.Descendants<TabControl>(d).FirstOrDefault() is { } t) t.SelectedIndex = index;
            }, settleMs: 800);
        }
    }

    private static void TypeInto(Window dialog, string text)
    {
        var box = Visuals.Descendants<TextBox>(dialog).FirstOrDefault(t => t.IsVisible && t.IsEnabled && !t.IsReadOnly);
        if (box is not null) box.Text = text;
    }

    /// <summary>Clicks the dialog's default button (OK/Save) so its validation shows.</summary>
    private static void ClickDefault(Window dialog)
    {
        var button = Visuals.Descendants<Button>(dialog).FirstOrDefault(b => b.IsDefault && b.IsVisible);
        try
        {
            button?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        }
        catch (InvalidOperationException)
        {
            // Valid input sets DialogResult, which a non-modal window refuses — means the dialog
            // accepted the input, so there is no error state to show.
        }
    }
}
