# Architecture

The WPF window injects its hardware adapter into the main view model. The adapter owns one LibreHardwareMonitor Computer. A serial worker owns initialization, reads and disposal. It checks cancellation between devices and awaits publication on the WPF dispatcher before waiting for the next polling interval. Driver calls are synchronous and can delay cancellation until the call returns.

The Hardware project owns device enumeration and unit identifiers. Core snapshots carry nullable measurement values. Windows storage inventory and performance counters complement LibreHardwareMonitor. The network provider measures traffic from interface counter differences using a monotonic clock. ICMP probes start on user request. Windows capability and permission checks determine which values are available.

Infrastructure writes selected numeric metrics to the local SQLite database using short transactions and a separate retention policy. It uses the Windows SQLite library, WAL and indexed time-range queries. The history view queries bucketed points for charts and raw stored values for statistics and exports. Process paths, account names and IP addresses are excluded from history.

The process pane samples only while visible. It normalizes CPU against logical processors and reads WDDM GPU engine counters when valid. Process termination requires explicit confirmation and the Windows provider checks the process creation time on the same handle used for termination.

Gaming identifies a target by PID and process creation time. Automatic Steam detection matches foreground executables against local library manifests. The app records sampled system hardware values during a session and stores aggregate results locally. The optional PresentMon console streams measurements from ETW for the chosen process. The capture adapter separates swap chains and bounds the sample store for frametime percentiles. The overlay is a separate, non-activating WPF window which displays the latest capture and hardware readings.

Diagnostics reads bounded time ranges from the Windows System log with EventLogReader and inventories minidumps using file metadata. The alert engine evaluates configured thresholds against serial hardware snapshots and sends active rule results to Diagnostics. Alert rules and recent history persist locally. Technical reports are created at the selected destination.

History retention persists in SQLite. Overlay preferences and alert settings persist in their own local files. Other general preferences apply to the current session. Installer artifacts are scheduled for distribution.
