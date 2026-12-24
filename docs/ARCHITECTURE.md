# Windows Setup Manager • архитектура

Целевая платформа — Windows 11 x64. Интерфейс WPF, системный слой C# 5 и .NET Framework 4.8 используют компоненты Windows. На этой машине есть компилятор Framework и WPF, но нет Rust SDK, современного .NET SDK и инструментария Slint. Выбор WPF позволяет собрать и запустить приложение на Windows, использовать UI Automation, системное масштабирование и управляемые WMI/COM API без поставки второго runtime. Производительность сравнения с Rust не измерялась.

## Границы доверия

Обычный интерактивный процесс показывает снимки Windows, планирует операции и ведёт журнал. Система сама запрашивает UAC при запуске отдельного штатного исполняемого файла с фиксированной командой. Исполнение команд из профилей, загруженных манифестов или полей ввода запрещено. Движок профилей изменяет только HKCU и хранит историю в LocalAppData. Для драйверов используется отдельный Wsm.DriverHost.exe в защищённом каталоге Program Files. Он принимает только тип операции и идентификатор выбора, заново считывает сведения из Windows, запрашивает подтверждение и ведёт машинный журнал в HKLM. Подробнее см. [Driver Center](DRIVER_CENTER.md). WUA использует настроенную системную службу обновлений. Приложение не слушает сеть.

## Implementation Plan

1. Инвентаризация через доступные локальные API. Ошибки источников должны оставаться различимы.
2. Предварительный просмотр профиля, сериализация операций, запись исходных значений на диск до первого изменения, обнаружение внешнего изменения при откате.
3. Установка в Program Files и переносимый архив. CI собирает тот же набор исходников.
4. Проверка на отдельной Windows VM, публикация стабильной версии только после матрицы приёмки и настройки доверия к издателю.

Для NVIDIA/AMD Display внешний EXE проходит Authenticode, затем обрабатывается закреплённым 7za.exe в обычном процессе. Выбор INF передаётся через хеш манифеста с перечнем файлов. Брокер копирует данные в защищённый рабочий каталог, отдельно проверяет подпись, PnP-совместимость и провайдера и подготавливает пакет. Связь с установкой обеспечивается совпадением ID экземпляра и SHA-256 INF в Driver Store. Сама установка и откат используют журнал и нативный механизм выбора драйвера.

## Единый поиск Driver Center

UnifiedDriverScan параллельно получает PnP-инвентаризацию, совместимые альтернативы локального Driver Store, применимые предложения WUA и метаданные официальных источников. Сопоставление происходит по instance ID и Hardware/Compatible IDs. Категории результатов отражают степень проверки: локальная версия того же поставщика выше текущей, локальная альтернатива, предложение Windows Update, предварительный внешний пакет, каталог или ошибка устройства. Ошибка одного источника не скрывает результаты остальных. Для отсутствующего исходного INF очередь отката недоступна; отображается диагностический маршрут Windows.

## Пакетное обновление и восстановление alpha.7

Брокер принимает список отпечатков выбранных совместимых узлов. Общая межпроцессная блокировка охватывает проверку, резервирование, подготовку пакетов WSM, привязку и откат. После подтверждения брокер читает точное исходное расположение пакета через SetupGetInfDriverStoreLocation, копирует дерево в защищённый каталог ProgramData и проверяет список файлов, размеры и SHA-256. Запись завершения публикуется только после проверки всех копий. В журнале каждая транзакция содержит GUID копии. Если исходный пакет отсутствует, брокер может восстановить его через SetupCopyOEMInf с повторным поиском подписанного совместимого узла. Возвращённое Windows имя INF сохраняется отдельным полем до DiInstallDevice. Старые записи без ссылки на резервную копию продолжают использовать исходный узел Driver Store.

## Единая очередь загрузки и обновления alpha.8

Смешанный запрос содержит до 20 элементов с типом источника, экземпляром устройства, отпечатком исходного активного INF и точным идентификатором выбора. Запрос адресуется по SHA-256 и читается брокером из фиксированного каталога LocalAppData. Для пакета производителя обычный процесс выполняет сетевую загрузку, проверку и распаковку, затем передаёт digest манифеста и SHA-256 INF. Для WUA передаётся точная редакция UpdateID/RevisionNumber. Брокер независимо повторяет проверки присутствующего устройства и копирует пакеты в защищённый рабочий каталог ProgramData. SetupCopyOEMInf возвращает фактическое имя INF; имя и хеш сопоставляются с подтверждённым совместимым узлом SetupAPI. После разрешения всех элементов выполняется существующий процесс резервирования, установки и наблюдения журнала.

## Optimization Center alpha.9

Движок профилей читает и сохраняет три вида параметров: фиксированные предпочтения HKCU, визуальные настройки `SystemParametersInfoW` и активную схему `PowerGetActiveScheme`/`PowerSetActiveScheme`. Один план не может содержать несколько целей питания. Перед записью всех изменений создаётся журнал v2 с исходным состоянием; проверка и откат используют фактическое значение и GUID. Прежний журнал v1 остаётся совместимым. Библиотека локальных именованных профилей сохраняет только идентификаторы каталога, отдельные от журнала. Импорт профиля не запускает изменения. Диагностика дисплеев и питания использует Win32 DisplayConfig и PowrProf, CPU/GPU — доступные счётчики WMI. Диагностика разработки читает регистрации приложений, локальные файлы, компоненты Windows и наличие имён команд в PATH без исполнения найденных файлов.

## Services and storage alpha.11

The native service manager opens the SCM for inventory and uses exact optional-service identities for configuration writes. Service startup type is the sole changed field; the original configuration and expected target are durably recorded in HKLM before the write. A machine-wide mutex serializes Winquora's service transactions. Restoration validates the original or expected changed state, and preserves conflict records when an independent administrator changes the configuration. The ordinary UI is read-only; an administrator may launch the installed app explicitly to make these changes.

Storage cleanup is a standard-user operation. Preview reads a bounded set of current-user files under two fixed local roots and records hash, file identity and supported metadata. Native handles protect the file and directory path during compression, SHA-256 verification, journal flush and deletion. A private backup directory and per-user mutex protect the operation. Restore verifies the recorded identity, refuses existing destinations with different content or metadata, recreates the original only after verification, and records finalization. The separate large-file analyzer reads metadata from an explicitly selected local folder and has no file removal entry point.

## Service runtime and backup retention alpha.12

Runtime controls reuse the service catalog, SCM configuration snapshot and machine-wide transaction lock. A separate HKLM runtime journal records the original running or stopped state and expected target. A verified target observation follows a successful, stable native request. Runtime recovery and startup-mode recovery are mutually exclusive for a service. Unverified or externally changed runtime states retain the journal, while a natural return to the original state can finalize it after revalidation. Native start/stop is never applied to dependents or a group of services.

Cleanup history uses metadata for restored-archive eligibility and performs exact hash verification only for a selected backup review. Release of an already redundant archive requires durable restoration evidence, reviewed file identity, reverified archive and original content under protected handles and explicit confirmation. It retains an intent and finalized marker plus the original journal. Volume overview and folder group analysis read real metadata and expose partial and unavailable results without a mutating entry point.

Alpha.13 cleanup scan reports measured category and counts, estimates conservative per-file workspace from source length, and checks the available backup volume before creating each archive. Explorer thumbnails are admitted only by direct cache directory and filename rules. The Recovery Center observes module journals separately, preserves provider failures, distinguishes historical records and candidates, and exports a local report only when explicitly selected. Path inclusion is optional and raw commands are excluded. Profile history inspection opens an existing lock without creating a directory or lock file.

## Alternate backup volume and safer service journals alpha.15

Cleanup's alternate archive destination is an explicitly selected fixed NTFS mount-manager volume. The preview binds root, GUID, serial number and volume metadata. Archive operations use the native volume GUID path and verify the opened handle against the exact mapped volume and protected current-user directory. The local authoritative history stores the volume binding and a preparation record before creating the external archive. Legacy same-volume records remain readable. Recovery resolves GUID and serial to the current unambiguous mapping, then verifies the private root and archive independently. An unavailable mapped volume disables recovery actions. Local journal and destination archive space are evaluated separately.

Service startup v2 journals distinguish the original intent from a verified target observation. Both startup and runtime recovery use explicit approved current observations and a bound finalize-only or reverse intent. A durable inverse intent precedes a reverse write or control request. A pending inverse and unverified legacy startup target retain their journals until the original configuration or state is observed. The service inventory and the bounded runtime operation support cancellation; an already submitted SCM request can continue independently. The engine retains the uncertainty and does not retry the inverse automatically.

## Physical disk and selected-service event diagnostics alpha.16

StorageHealthInventory queries the local Windows Storage namespace with bounded enumeration and retains the provider's physical-disk fields. Reliability counters are joined by the documented object association and the corresponding internal DeviceId. An incomplete, duplicate or mismatched observation leaves unavailable counters visible. The Storage health card runs only on explicit request and caches its latest partial or completed snapshot. Cancellation applies at safe provider boundaries.

ServiceEventDiagnostics reads only the local System event log, with a constant SCM warning/error query and bounded time, records and messages. Service name matching uses exact structured string fields. The current display name is eligible after a fresh SCM identity check establishes uniqueness. The local report describes the match and recorded event metadata. Provider failures and incomplete observations retain explicit statuses.

## Selected cleanup categories and cooperative cancellation alpha.17

The cleanup preview includes an immutable canonical category selection. Existing callers scan all three supported categories, and the expanded API accepts only their exact identifiers. The reviewed candidate must belong to the selected preview categories. Destination metadata enumeration, read-only archive verification and transaction waiting share cancellation checks at safe boundaries. The archive verification uses the existing identity, ACL and content gates and returns evidence only after completion.

The service dependency overview uses the completed inventory observation as its sole source, with separate directed traversals of recorded prerequisites and dependents. It resolves canonical names through an index, reports groups, missing or ambiguous rows and observed cycles, and bounds depth and examined references. SCM writes retain the existing independent fresh preflight.

## Archive integrity observation and service recovery time alpha.18

A distinct cancellable retained-archive verification operation reads the fresh journal and exact current volume binding, verifies the archived file identity and private ACL, then checks the recorded raw compressed hash and original decompressed content hash. Its result and observation time are transient and are excluded from journal serialization. Actual restoration checks the raw compressed hash whenever recorded, uses the held native archive handle for content verification and copying, and verifies archive identity and permissions again before committing the original path. Legacy archives without a raw hash retain payload integrity verification.

Service journals preserve the exact numeric UTC creation ticks for new records. The value is included in journal identity matching and survives target and inverse markers. The timestamp is descriptive evidence and does not authorize service controls. Legacy records keep their existing state semantics and an unavailable creation time.

## Cleanup age, storage events and service recovery review alpha.19

Cleanup previews bind the selected age (14, 30 or 90 days) and the scanned UTC cutoff. The candidate's native creation and last-write time must satisfy the selected age during the scan and while the source handle remains open across archive preparation and final removal. The application also checks the current time cutoff, so a reviewed preview cannot widen eligibility.

The local event-log reader is shared by service and storage diagnostics. StorageEventDiagnostics uses a fixed System provider and severity query, validates each returned provider, log, level and UTC timestamp, limits native reading and formatted message length, and groups the validated observations by provider and event ID. The user opens the report explicitly, and the contents remain local.

ServiceRecoveryReview independently observes the startup and runtime journal records, validates them, queries SCM with read access, checks existing inverse-operation prerequisites, and detects journal changes during the read. The view explains observed original, verified target, conflicting and unavailable states and reports relevant configuration differences. Actual restoration retains its own explicit confirmation and independently revalidates current records and SCM observations.

## Exact-path exclusions and trigger metadata alpha.20

The cleanup module stores current-user exact-path exclusions as bounded immutable GUID records under its protected local backup root. Records describe a supported category and validated relative path. The preview binds the observed exclusion revision, including record identity and byte hash, and omits exact matched paths using conservative case-insensitive comparison. During apply the module rereads the protected store under transaction locks and refuses an unavailable revision, a changed revision or an excluded selected path before archive preparation. Individual removal reopens the exact ordinary metadata file with deletion access and verifies identity, security and byte hash on that retained handle. A malformed bounded private record can be explicitly re-reviewed and removed; unsafe names, access or type remain unavailable. Source archive and restoration journals are separate.

ServiceTriggerOverview reads the selected name with query-only SCM access and `SERVICE_CONFIG_TRIGGER_INFO`. Metadata and all pointer extents are validated against the bounded native buffer before extraction of trigger action/type/subtype and condition count. Raw condition contents remain unread by the report. Cancellation and an unavailable record are represented distinctly from a successful empty trigger list.

## Session archive verification and system restore points alpha.21

Batch archive verification freezes a bounded unique selection from one recorded cleanup session, then calls the existing fresh read-only verification for each item. It reports raw/payload or payload-only evidence, unavailable or failed observations, and cancellation placeholders in the same selection order. A failed progress observer cannot erase completed verification results. The batch never selects archive paths directly from mutable UI objects. Strict canonical exclusion records reject ambiguous JSON, unexpected properties and coercions. The final recorded exclusion revision is rechecked while the source and verified backup/journal handles remain open immediately before native source removal; a changed or unavailable list stops further work and preserves the current source and any ready recovery evidence.

The Windows restore-point provider is separate from the application journals. Its local WMI inventory is bounded, carries native sequence and time metadata, and is client/admin gated for creation. A one-use approved plan binds the full current inventory and an exact unique name. The operation revalidates the plan and client permissions, calls the fixed WMI method once, and confirms only an exact newly observed sequence and description with supported metadata. Windows creation policy, time limits and missing readback are reflected in the outcome. The release workflow also requires the direct creation acceptance job on a disposable Windows 11 ARM64 client running the x64 application under emulation.

## Measured cleanup observations and additional query-only diagnostics alpha.22

Cleanup preview category summaries are produced directly from traversal decisions. Examined entries reconcile with candidates, exact exclusions, age, explicit unsupported/unsafe policy, size checks, verification failures and queued ordinary directories. Traversal failures are separate events. Limit and missing-root states remain visible, and later selected categories have separate unscanned summaries. The summary has no authority over an apply operation and exposes no skipped paths.

The service failure-policy report queries SCM level 2 and level 4 independently, validates the returned native buffer and reports ordered action codes, delays, reset interval, the non-crash flag and configured command/message presence. The raw command and message strings are never materialized in the report.

VolumeTrimDiagnostics binds the currently observed ready fixed/removable volume through its mount-manager GUID, direct mapping, serial, filesystem and capacity, opens the exact GUID device handle with desired access zero, submits the storage read-only property query and checks structure bounds and the boolean. The identity is reobserved before publishing the observation. Device-reported TRIM is independent of the existing OS notification configuration query.

## Startup folder quarantine, candidate review and disk extents alpha.23

The direct current-user Startup folder module has an independent protected journal and holds confirmed ordinary `.lnk` / `.url` files as inert `.held` entries. The engine binds the current Known Folder and exact native directory/volume identity, source file identity, content SHA-256 and original permissions in a canonical durable record before renaming. It requires the same fixed local NTFS volume and uses a pinned verified destination directory handle with a no-overwrite relative native rename. Restore intent, verification and completion are independently reconciled with actual identities after a restart. Unverified metadata remains an unavailable observation; duplicate orphan marker identifiers do not count as verified records. The existing HKCU Run journal also uses strict canonical decoding and exact readback before removal or finalization.

The cleanup UI filters and sorts immutable reviewed candidates by local displayed values. Selecting a category under an active filter applies to explicitly matched candidates. Hidden selected identities remain counted and are included in the final confirmation. All exclusion, age, category, identity and archive checks stay in the existing operation engine.

The native volume query layer shares a fixed desired-access-zero handle path for the two documented metadata request codes. Disk extents are decoded from a bounded array with checked native widths, count, lengths and offsets. The volume identity is independently observed before and after the query. A reported disk number identifies the current Windows storage layout; historical event attribution requires independent evidence.

## Verified recovery and scheduled startup inventory alpha.24

The strict journal shape comparator parses object membership with ordinal keys, rejects duplicates at any depth, compares scalar tokens exactly and preserves array order while allowing reflection-dependent object field order. Startup and runtime service journals and cleanup archives, preparations and release intents are validated against emitted field sets. Historical cleanup and service writer layouts are explicit. Runtime control requires an independent own-process service identity. Shared-host legacy journals permit read-only review and explicit finalization of the already observed original state, with no inverse service control.

Cleanup recovery distinguishes an exact restored original awaiting its completion marker from a fully finalized record. Finalization pins the read-locked original and archive, checks exact payload and metadata, writes the marker and reconciles. Stale finalization intent cannot write or recreate a source file. A finalized record with a subsequently absent original retains its archive and displays the current absence.

ScheduledStartupTasks uses the fixed local Task Scheduler COM class and a bounded, cooperative read of folders, task identities, status and XML. The parser prohibits DTDs and exposes bounded trigger/account/action observations. Raw XML and action arguments stay outside UI reports. No task control is issued by inventory. The NTFS dirty flag uses a third fixed, read-only filesystem control and a GENERIC_READ volume handle when permitted, retaining exact identity checks and validating the returned DWORD.

## Windows integrity diagnostics and opt-in crash dumps alpha.25

The cleanup engine separates the default category set from the full allowed set. The optional crash dump category accepts only direct ordinary files with a recognizable minidump header and bounded stream table in the documented per-user directory. Its content gate precedes the exact hash at preview and exclusive apply. The existing copy, journal, exclusion, removal and recovery mechanisms remain shared.

ComponentHealthDiagnostics binds the exact trusted DISM library and restricts sessions to the running Windows image, with serialized native lifecycle and explicit native cancellation event. Each HRESULT contributes recorded evidence. SFC verification reuses the bounded owned-process capture, fixed system executable and verification-only arguments. The UI exposes actual native progress, diagnostic outcomes and separate explicit Windows repair actions. Native diagnostic acceptance executes on disposable hosted Windows before release.

## Native metadata analysis and durable record publication alpha.26

LargeFileMetadataScan starts from the verified volume GUID, walks exact direct directory names with relative native opens, and enumerates using pinned directory handles. File inspection uses attribute-only handles and verifies native identity, normalized volume path, parent ancestry and current name before committing each observation. The scan aggregates logical sizes by folder and reports observed allocation, path coverage and multi-linked paths independently.

Private data records for cleanup, exclusions, release intents and Startup Folder use direct relative creation in a verified private directory. Staged bytes are flushed and verified before the fixed no-replace native rename. The final pinned file identity, security and exact bytes are verified again. An interrupted staging entry remains a non-authorizing observation. Legacy empty private markers can be completed by an explicit recovery action with fresh source/archive or shortcut verification. Nonempty invalid markers remain preserved. Missing parent directories are surfaced with archive verification available, and a stale finalize-only approval remains limited to its reviewed operation.
