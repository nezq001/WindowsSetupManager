<p align="center">
  <img src="branding/Winluma.png" alt="" width="96">
</p>
<h1 align="center">Winluma</h1>
<p align="center"><strong>Make Windows yours.</strong><br>
Настраивайте Windows 11, находите совместимые драйверы и отменяйте поддерживаемые изменения.</p>
<p align="center">
  <a href="https://github.com/nezq001/WindowsSetupManager/releases/latest"><strong>Скачать стабильную версию</strong></a> ·
  <a href="#features">Возможности</a> ·
  <a href="#docs">Документация</a> ·
  <a href="README.en.md">English</a>
</p>
<p align="center">
  <a href="https://github.com/nezq001/WindowsSetupManager/releases"><img alt="GitHub Release" src="https://img.shields.io/github/v/release/nezq001/WindowsSetupManager?color=207c69"></a>
  <img alt="Windows 11 x64" src="https://img.shields.io/badge/Windows_11-x64-4057bd">
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-586170"></a>
</p>

**Winluma 1.2.0 в разработке.** [Стабильная версия 1.1.0](https://github.com/nezq001/WindowsSetupManager/releases/tag/v1.1.0) выпущена под прежним именем **Winquora**. Установщик и приложение не подписаны. Ниже показана разрабатываемая версия.

![Обзор системы в разрабатываемой версии Winluma](docs/screenshots/dashboard.png)

<p align="center">
  <a href="docs/screenshots/drivers.png"><img alt="Драйверы" src="docs/screenshots/drivers.png" width="32%"></a>
  <a href="docs/screenshots/profiles.png"><img alt="Профили" src="docs/screenshots/profiles.png" width="32%"></a>
  <a href="docs/screenshots/tweaks.png"><img alt="Настройки Windows" src="docs/screenshots/tweaks.png" width="32%"></a>
</p>
<p align="center"><a href="docs/screenshots/drivers.png">Драйверы</a> · <a href="docs/screenshots/profiles.png">Профили</a> · <a href="docs/screenshots/tweaks.png">Настройки Windows</a></p>

<a id="features"></a>

## Возможности

- **Драйверы.** Найдите совместимые пакеты в локальном хранилище, Windows Update и поддерживаемых каталогах производителей. Сравните версии и источники перед установкой.
- **Настройки Windows.** Отметьте отдельные параметры и проверьте список изменений до применения.
- **Профили.** Начните с Gaming, Work, Developer или Balanced. Измените подборку под себя, сохраните её или перенесите на другой компьютер в JSON.
- **Диагностика.** Проверьте состояние накопителей, сеть, автозагрузку, зависимости служб и целостность Windows.
- **Установка программ.** Выберите пакеты для установки через WinGet. Потребуются App Installer и доступ к источнику пакетов.
- **Восстановление.** Просмотрите журнал и верните поддерживаемые настройки, временные файлы или пакеты драйверов. Для возврата нужны сохранённые копии и совместимое текущее состояние.

## Загрузка и установка

Потребуются **Windows 11 x64** и .NET Framework 4.8 или новее. Выберите файл из [выпуска 1.1.0](https://github.com/nezq001/WindowsSetupManager/releases/tag/v1.1.0).

| Пакет | Когда выбрать |
|---|---|
| [Setup x64](https://github.com/nezq001/WindowsSetupManager/releases/download/v1.1.0/WindowsSetupManager-Setup-x64.exe) | Для установки всем пользователям или обновления поверх 1.0.0. Включает административный компонент для работы с драйверами. |
| [Portable x64](https://github.com/nezq001/WindowsSetupManager/releases/download/v1.1.0/WindowsSetupManager-Portable-x64.zip) | Распакуйте в отдельную папку и запустите WindowsSetupManager.exe. Для установки и отката драйверов нужен Setup. |

**Перед запуском 1.1.0** сверьте SHA-256 со [списком контрольных сумм](https://github.com/nezq001/WindowsSetupManager/releases/download/v1.1.0/SHA256SUMS.txt). Сумма позволяет проверить содержимое файла, но не подтверждает личность издателя. Windows может показать предупреждение SmartScreen. Версия 1.1.0 умеет искать выпуски. Обновлять приложение нужно вручную, встроенного отката приложения нет.

## Безопасность и данные

Сведения о системе и журналы хранятся на вашем ПК. Начать можно с просмотра без изменений. Для отдельных действий Windows запросит UAC или потребуется запуск с правами администратора. Перед установкой драйвера проверяются совместимость и подпись пакета. Храните отдельную копию важных файлов.

Проверка выпусков, поиск драйверов и загрузка программ обращаются к внешним сервисам. Автоматическая проверка выпусков по умолчанию выключена. Winluma не устанавливает службу удалённого управления. [Подробнее о безопасности](SECURITY.md).

<a id="docs"></a>

## Документация и поддержка

- [Быстрый старт, частые вопросы и решение проблем](docs/user/README.md) · [Ограничения](docs/user/KNOWN_ISSUES.md)
- [Испытания](docs/testing/TEST_RESULTS.md) · [Изменения](CHANGELOG.md) · [Сборка и участие](CONTRIBUTING.md)
- [Сообщите об ошибке](https://github.com/nezq001/WindowsSetupManager/issues) без личных данных. Для уязвимостей используйте [закрытый канал](SECURITY.md).

Код проекта распространяется по [лицензии MIT](LICENSE). Для сторонних инструментов действуют их собственные лицензии.
