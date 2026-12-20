# Perf harness

Load, soak and backlog tests for the mail path, without a tenant. One process hosts the real
SMTP listener (with connection gate), `SmtpMessageStore`, `MailQueueWriter`, `QueueProcessor`,
`GraphApiClient`, `MetricsService` (SQLite) with its collector, and Serilog file logging. Only the
Graph HTTP endpoint is replaced: `FakeGraphHandler` sits at the bottom of the Graph SDK pipeline
(retry/redirect middleware stay real) and answers sendMail, draft, upload-session and slice
requests with a configurable latency, bandwidth and 429 rate.

Not included: Windows-only parts (registry key ring, certificate store, AMSI, event log) and the
monitoring/report/update/telemetry workers, which are not on the mail path.

```bash
export EnableWindowsTargeting=true
dotnet build tools/PerfHarness -c Release
H=tools/PerfHarness/bin/Release/net10.0/GraphMailer.PerfHarness
$H                       # lists all options
# one scenario: serve + load + settle, output under $PERF_OUT/<name>
PERF_OUT=/tmp/perf tools/PerfHarness/run.sh A2 "--no-delivery" "--connections 10 --messages 300" 1
# backlog: 20,000 queued mails, drain rate and CPU per polling tick
$H serve --prefill 20000 --exit-when-drained --graph-latency 300
```

`serve` writes `samples.csv` (CPU, working set, private bytes, GC heap, allocations, handles,
threads, queue length, Graph calls) every `--sample` seconds and prints a `SUMMARY` line on exit.
`--nodelay` is an experiment: Nagle off on the listener socket (see the performance report).

`run-windows.ps1` runs the main scenarios on Windows; `windows-measure.ps1` measures an installed
release (service start, memory, SMTP round trips, ConfigTool start). Both run in
`.github/workflows/perf-windows.yml` on the analysis branch.
