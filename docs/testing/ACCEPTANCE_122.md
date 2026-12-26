# Winluma 1.2.2 · кандидат 8fd45e3

[Сборка](https://github.com/nezq001/Winluma/actions/runs/51870220371) прошла проверку UI, запуск Portable, установку и удаление на Windows Server. [Переход с 1.2.1](https://github.com/nezq001/Winluma/actions/runs/51870541687/job/160366438306) прошёл на Windows 11 Enterprise LTSC Evaluation x64 26100. Настройки и одна запись удаления сохранились. В [чистой VM](https://github.com/nezq001/Winluma/actions/runs/51870541687/job/160366437978) Portable и Setup запустились, WinGet был недоступен, соединение с GitHub не установлено. [Повторный запуск](https://github.com/nezq001/Winluma/actions/runs/51872281291) использует один сетевой адаптер.

SHA-256 Setup `e62c0a5afc08dfa40c61e4876c718f896ded82cdd405916727626a2349567c21`. Portable `434cab9719c677f938869acbf6208cd7217dd3ff05aeb0598b2ebe1b04a12cd1`. Издатель не подтверждён.


## Результат повторного испытания

[Чистая система и обновление](https://github.com/nezq001/Winluma/actions/runs/51872281291) прошли в двух изолированных гостях с одним сетевым адаптером. Проверены запуск Setup и Portable, Stable и Beta, сохранение настроек при переходе с 1.2.1. В госте LTSC отсутствовал WinGet. Эта проверка подтвердила сообщение о недоступности. Установка программы через WinGet не проверена. [Наличие WinGet на Windows Server](https://github.com/nezq001/Winluma/actions/runs/51870637047) проверено отдельно.

Эти результаты и хеши относятся только к 8fd45e3. [Рабочая ветка](READINESS.md) требует повторного испытания.