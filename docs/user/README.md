# Первые шаги в Winluma

[English](#english) · [Загрузки](https://github.com/nezq001/Winluma/releases/latest) · [Ограничения](KNOWN_ISSUES.md)

## Выберите пакет

Для установки и возврата драйверов нужен Setup. Для просмотра сведений о компьютере подойдёт Portable. Распакуйте архив в отдельную папку с ограниченным доступом на запись. Запускайте приложение из неё.

У опубликованной 1.2.1 нет цифровой подписи. В папке с загрузками откройте PowerShell и выполните команду для выбранного пакета.

```powershell
Get-FileHash .\Winluma-Setup-x64.exe -Algorithm SHA256
Get-FileHash .\Winluma-Portable-x64.zip -Algorithm SHA256
```

Сравните результат с SHA256SUMS.txt именно от этого выпуска. При несовпадении остановитесь. Проверка целостности не подтверждает издателя.

## Предварительная сборка из ветки разработки

В сборке для испытаний доступна локальная справка по клавише F1. Esc закрывает справку. Комбинация Ctrl+K переводит фокус в поиск. [Снимки интерфейса](../testing/READINESS.md) показывают промежуточную сборку на отдельной машине.

* Если проверка частичная, изучите недоступные источники. Повторная локальная диагностика не запускает сетевой поиск драйверов.
* Если отмеченные версии доступны только для сравнения, кнопка установки останется выключенной. В этой ветке автоматическая привязка ограничена проверенным переходом между двумя версиями NetKVM. Подготовка внешнего пакета может добавить его в Driver Store без привязки к устройству.
* Если настройка скрыта фильтром, проверьте весь выбор перед применением. Для восстановления отдельного параметра откройте «Восстановление» и проверьте запись журнала.
* При удалении приложения Windows сохраните важные данные заранее. Наличие ссылки на Microsoft Store не гарантирует доступность приложения или возврат его данных.

## Что проверить сначала

1. Откройте «Обзор системы». Если источник недоступен, проверьте права и доступность соответствующей функции Windows.
2. В разделе «Профили» выберите сценарий. Проверьте выбранные параметры, снимите лишние отметки и изучите предварительный просмотр. [Настройки и профили](../OPTIMIZATION.md).
3. В разделе «Восстановление» проверьте доступные записи. Сохраняйте важные файлы отдельно. [Журнал операций](../RECOVERY_CENTER.md) · [Точки восстановления](../SYSTEM_RESTORE.md).

## Как включить проверку обновлений

В настройках выберите «Раз в день» или «Раз в неделю». Проверка выполняется при запуске, когда прошёл выбранный интервал. Для предварительных версий выберите «Включая beta и RC». У каждого канала своя дата последней успешной проверки. Кнопка «Проверить обновления Winluma» работает и при выключенной автопроверке.

Если GitHub временно отклонил запрос, повторите проверку позже. Частые повторные запуски не снимают ограничение. Для установки 1.2.1 скачайте пакет вручную.

## Частые вопросы и решение проблем

**Почему в названии программы указано Winquora?** Это имя выпуска 1.1.0. Дождитесь завершения операций с драйверами, закройте прежнюю версию и запустите [Setup 1.2.1](https://github.com/nezq001/Winluma/releases/tag/v1.2.1) поверх существующей установки. Проверьте язык, профили и записи восстановления.

**Нужно ли переносить данные?** Нет. Приложение продолжает использовать прежний идентификатор установки, каталоги WindowsSetupManager в LocalAppData и ProgramData и прежние ключи реестра. Не переименовывайте их вручную. Повторный запуск Setup не требует переноса данных. Установка Portable отдельно не заменяет установленную версию.

**Устройство не получило обновление.** Проверьте точную модель и доступность источника. Если не подтверждены подпись и совместимость, не принуждайте Windows к установке. [Driver Center](../DRIVER_CENTER.md) · [Пакеты производителей](../VENDOR_DRIVERS.md).

**Настройки не восстанавливаются.** Проверьте, не меняла ли состояние другая программа. При конфликте сохраните журнал и исходные копии. Если архив очистки находится на другом томе, подключите тот же том. [Очистка](../STORAGE_CLEANUP.md) · [Службы](../SERVICE_MANAGER.md) · [Автозагрузка](../STARTUP_MANAGER.md).

**Проверка обновлений не отвечает.** Проверьте подключение и повторите запрос вручную. В Winquora 1.1.0 после переименования репозитория потребуется вручную скачать Winluma. В 1.2.1 встроенной установки и отката приложения нет. При запрете доступа к GitHub уточните политику сети у администратора.

[Состояние накопителей](../STORAGE_HEALTH.md) · [Файловая система](../FILESYSTEM_CHECK.md) · [Целостность Windows](../REPAIR_DIAGNOSTICS.md)

<a id="english"></a>

## Getting started and troubleshooting

In Preferences, choose Daily or Weekly to check at startup when the interval has elapsed. Select Include beta and RC for previews. Each channel tracks successful checks separately. Manual checks remain available when automatic checks are off. If GitHub limits requests, try again later.

Choose Setup for driver changes. For a portable system overview, extract the ZIP into a private folder. Compare the SHA-256 of the file with the matching release. Winluma 1.2.1 is unsigned.

- **Upgrading.** Close the previous app and run Setup over it. Check your language, profiles and recovery history. Leave existing data directories and registry keys unchanged.
- **No driver match.** Check the exact device model and online source. Avoid forcing an incompatible package.
- **Recovery blocked.** Reconnect the original backup volume. If another tool changed the setting, keep the journal and backup while investigating.
- **Update check failed.** Check network access to GitHub. Winquora 1.1.0 cannot follow GitHub redirects. Winluma 1.2.1 requires manual installation and has no application rollback.

[Known issues](KNOWN_ISSUES.md) · [Recovery Center](../RECOVERY_CENTER.md) · [Report an issue](https://github.com/nezq001/Winluma/issues)
