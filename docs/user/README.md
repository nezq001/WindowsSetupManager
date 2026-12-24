# Первые шаги в Winluma

[English](#english) · [Загрузки](https://github.com/nezq001/WindowsSetupManager/releases/latest) · [Ограничения](KNOWN_ISSUES.md)

## Выберите пакет

Для установки и возврата драйверов нужен Setup. Для просмотра сведений о компьютере подойдёт Portable. Распакуйте архив в отдельную папку с ограниченным доступом на запись. Запускайте приложение из неё.

У опубликованной 1.1.0 нет цифровой подписи. В папке с загрузками откройте PowerShell и выполните команду для выбранного пакета.

```powershell
Get-FileHash .\WindowsSetupManager-Setup-x64.exe -Algorithm SHA256
Get-FileHash .\WindowsSetupManager-Portable-x64.zip -Algorithm SHA256
```

Сравните результат с SHA256SUMS.txt именно от этого выпуска. При несовпадении остановитесь. Проверка целостности не подтверждает издателя.

## Что проверить сначала

1. Откройте «Обзор системы». Если источник недоступен, проверьте права и доступность соответствующей функции Windows.
2. В разделе «Профили» выберите сценарий. Проверьте выбранные параметры, снимите лишние отметки и изучите предварительный просмотр. [Настройки и профили](../OPTIMIZATION.md).
3. В разделе «Восстановление» проверьте доступные записи. Сохраняйте важные файлы отдельно. [Журнал операций](../RECOVERY_CENTER.md) · [Точки восстановления](../SYSTEM_RESTORE.md).

## Частые вопросы и решение проблем

**Почему в названии программы указано Winquora?** Это имя выпуска 1.1.0. Переходная версия Winluma 1.2.0 готовится. После её публикации закройте прежнюю версию, дождитесь завершения операций с драйверами и запустите новый Setup поверх существующей установки. Проверьте язык, профили и записи восстановления.

**Нужно ли переносить данные?** Нет. Приложение продолжает использовать прежний идентификатор установки, каталоги WindowsSetupManager в LocalAppData и ProgramData и прежние ключи реестра. Не переименовывайте их вручную. Повторный запуск Setup не требует переноса данных. Установка Portable отдельно не заменяет установленную версию.

**Устройство не получило обновление.** Проверьте точную модель и доступность источника. Если не подтверждены подпись и совместимость, не принуждайте Windows к установке. [Driver Center](../DRIVER_CENTER.md) · [Пакеты производителей](../VENDOR_DRIVERS.md).

**Настройки не восстанавливаются.** Проверьте, не меняла ли состояние другая программа. При конфликте сохраните журнал и исходные копии. Если архив очистки находится на другом томе, подключите тот же том. [Очистка](../STORAGE_CLEANUP.md) · [Службы](../SERVICE_MANAGER.md) · [Автозагрузка](../STARTUP_MANAGER.md).

**Проверка обновлений не отвечает.** Проверьте подключение и повторите запрос вручную. В 1.1.0 встроенной установки и отката приложения нет. При запрете доступа к GitHub уточните политику сети у администратора.

[Состояние накопителей](../STORAGE_HEALTH.md) · [Файловая система](../FILESYSTEM_CHECK.md) · [Целостность Windows](../REPAIR_DIAGNOSTICS.md)

<a id="english"></a>

## Getting started and troubleshooting

Choose Setup for driver changes. For a portable system overview, extract the ZIP into a private folder. Compare the SHA-256 of the file with the matching release. Version 1.1.0 is unsigned and uses the previous name, Winquora.

- **Upgrading.** When the transition release is available, close the previous app and run Setup over it. Check your language, profiles and recovery history. Leave existing data directories and registry keys unchanged.
- **No driver match.** Check the exact device model and online source. Avoid forcing an incompatible package.
- **Recovery blocked.** Reconnect the original backup volume. If another tool changed the setting, keep the journal and backup while investigating.
- **Update check failed.** Check network access to GitHub. Release 1.1.0 requires manual installation and has no application rollback.

[Known issues](KNOWN_ISSUES.md) · [Recovery Center](../RECOVERY_CENTER.md) · [Report an issue](https://github.com/nezq001/WindowsSetupManager/issues)
