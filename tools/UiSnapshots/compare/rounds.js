// Which views each redesign round changed on purpose (prefixes of pair ids), so the gallery can
// filter by round. Add a round when it is built; list only views whose content or layout the
// round changed, not ones that merely show the new window frame.
window.ROUNDS = [
  { key: "r1", label: "Runde 1", title: "Fenster und Status", items: [
    "seiten/status/" ] },
  { key: "r2", label: "Runde 2", title: "Access Control und About", items: [
    "seiten/access-control/", "seiten/about/" ] },
  { key: "r2b", label: "Runde 2b", title: "Tabellen, Routing, Status-Details", items: [
    "seiten/access-control/", "seiten/status/window", "seiten/status/full", "seiten/status/expanded" ] },
  { key: "r3", label: "Runde 3", title: "Dialoge, Meldungen, Servers & TLS, IP Filtering", items: [
    "dialoge/pattern/", "dialoge/ip-entry/", "dialoge/listener/", "dialoge/user/", "dialoge/password/",
    "dialoge/password-prompt/", "dialoge/sender-route/", "dialoge/sendas-script/", "dialoge/migration-info/",
    "meldungen/", "seiten/servers-tls/", "seiten/ip-filtering/", "seiten/access-control/routing-info" ] },
  { key: "r3b", label: "Runde 3b", title: "Passwortfeld, Platzhalter, Info-Popup", items: [
    "dialoge/user/", "dialoge/password/", "dialoge/password-prompt/", "dialoge/pattern/", "dialoge/ip-entry/",
    "dialoge/sender-route/", "dialoge/listener/", "dialoge/sendas-script/", "seiten/graph-api/",
    "seiten/backup/", "seiten/notifications/", "seiten/access-control/routing-info" ] },
  { key: "r4a", label: "Runde 4a", title: "Graph API, Notifications, Backup im Einstellungs-Layout", items: [
    "seiten/graph-api/", "seiten/notifications/", "seiten/backup/" ] },
  { key: "r4b", label: "Runde 4b", title: "Listen aufklappbar, Einheiten im Titel, Beschreibungen, Monitoring", items: [
    "seiten/monitoring/", "seiten/notifications/", "seiten/backup/", "seiten/graph-api/", "seiten/ip-filtering/",
    "seiten/access-control/senders", "seiten/access-control/recipients", "seiten/access-control/validation",
    "seiten/access-control/routing", "seiten/access-control/full", "seiten/servers-tls/window", "seiten/servers-tls/full",
    "seiten/about/" ] },
  { key: "r5a", label: "Runde 5a", title: "Messages, Logs, Mail Queue: Suchfeld, Befehlsleiste, Detailbereich", items: [
    "seiten/messages/", "seiten/logs/", "seiten/mail-queue/" ] },
  { key: "r5b", label: "Runde 5b", title: "Metrics, Auswahlspalte, Log-Details", items: [
    "seiten/metrics/", "seiten/messages/", "seiten/logs/", "seiten/access-control/", "seiten/ip-filtering/",
    "seiten/notifications/", "seiten/backup/", "seiten/servers-tls/" ] },
  { key: "r5c", label: "Runde 5c", title: "Metrics-Kacheln wie auf der Statusseite", items: [
    "seiten/metrics/" ] },
  { key: "r6", label: "Runde 6", title: "Malware Scan, Message Rules, Recommendations, Regel-Dialoge", items: [
    "seiten/malware-scan/", "seiten/message-rules/", "seiten/recommendations/",
    "dialoge/rule/", "dialoge/rule-condition/", "dialoge/rule-action/", "dialoge/rule-tester/" ] },
  { key: "r6b", label: "Runde 6b", title: "Platzhalter, Schalter mit Erklärung, Regeln aktivieren/deaktivieren", items: [
    "seiten/metrics/", "seiten/message-rules/", "seiten/malware-scan/",
    "dialoge/rule/", "dialoge/rule-condition/", "dialoge/rule-action/", "dialoge/rule-tester/" ] },
  { key: "r7", label: "Runde 7", title: "Absender-Verzeichnis und Entra-Einrichtung", items: [
    "dialoge/sender-directory/", "dialoge/entra-setup/" ] },
  { key: "r8", label: "Runde 8", title: "Suche in der Titelleiste, Entra-Einrichtung im Ablauf", items: [
    "seiten/search/", "dialoge/entra-setup/" ] },
  { key: "r9", label: "Runde 9", title: "Regeln einheitlich: Routing-Listen, Diagrammfarben, Passwort-Platzhalter", items: [
    "seiten/search/", "seiten/metrics/", "seiten/access-control/routing", "dialoge/password-prompt/" ] },
  { key: "r10", label: "Runde 10", title: "Navigation in zwei Ebenen, MD>_-Logo, About", items: [
    "seiten/status/window", "seiten/status/nav-collapsed", "seiten/about/", "seiten/access-control/",
    "seiten/servers-tls/" ] },
  { key: "r10b", label: "Runde 10b", title: "Seitentitel als Breadcrumb, Logo in Originalfarbe", items: [
    "seiten/about/", "seiten/access-control/", "seiten/servers-tls/", "seiten/ip-filtering/", "seiten/graph-api/",
    "seiten/monitoring/", "seiten/messages/" ] },
];
