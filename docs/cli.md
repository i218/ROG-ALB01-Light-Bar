# Командная строка: lightbar.ps1

`lightbar.ps1` управляет лампой напрямую, без LightBar.exe и без API. Он подключает `src\LightBarCore.cs` и `ScreenLightBarHid.dll` из своей папки. Пресеты читаются из `settings.json` той же папки, если файл есть.

Скрипт работает и из 64-битного PowerShell: он сам перезапускается в 32-битном (`SysWOW64\WindowsPowerShell`), потому что DLL лампы 32-битная. Первый запуск медленнее на пару секунд: компилируется `LightBarCore.cs`.

Если LightBar.exe тоже запущен, оба управляют одной лампой независимо. Окно узнает об изменениях, когда его активируют или нажмут «Обновить». Чтобы окно и трей сразу видели изменения, пользуйтесь [API](api.md).

## Команды

```powershell
.\lightbar.ps1 [команда] [параметры]
```

| Команда | Что делает | Параметры |
|---|---|---|
| `status` (по умолчанию) | Модель, серийный номер, прошивка, белый, RGB, перегрузка по питанию | — |
| `white` | Белый свет, мгновенно | `-Brightness` 0–100 (по умолчанию 60), `-Kelvin` 2700–6500 (5000) |
| `raw` | Сырые каналы белого, мгновенно | `-Cold`, `-Warm` 0–255, сумма ≤ 178 |
| `rgb` | RGB-эффект, мгновенно | `-Effect` `off`/`static`/`breath`/`strobe`/`cycle`/`rainbow` (`static`), `-R`, `-G`, `-B` 0–255 (по умолчанию 255) |
| `off` | Плавно гасит белый и RGB | `-Fade` 0–3000 мс (350) |
| `preset` | Без имени — список пресетов, с именем — плавный переход | имя, `-Fade` 0–3000 мс (350) |

Общий параметр `-Serial` выбирает лампу по серийному номеру, если их несколько. Без него берётся первая найденная.

## Примеры

```powershell
.\lightbar.ps1 status
.\lightbar.ps1 white -Brightness 60 -Kelvin 4000
.\lightbar.ps1 rgb -Effect breath -R 255 -G 0 -B 128
.\lightbar.ps1 rgb -Effect rainbow
.\lightbar.ps1 rgb -Effect off
.\lightbar.ps1 off -Fade 800
.\lightbar.ps1 preset
.\lightbar.ps1 preset Ночь
.\lightbar.ps1 raw -Cold 100 -Warm 40
```

Пример вывода `status`:

```
Лампа:  ROG Aura Monitor Light Bar (ALB01), SN <серийный номер>, прошивка ADLA3-AR32-0104
Белый:  100 %, ~5048 K (каналы 6500K=110 2700K=68)
RGB:    Static 0,0,0
Перегрузка по питанию: нет
```

`Static 0,0,0` означает, что RGB выключен: так его выключает и DisplayWidget Center.

## Ошибки

Скрипт останавливается с ошибкой (`$ErrorActionPreference = 'Stop'`), если:
- лампа не найдена;
- не загрузилась DLL;
- в `raw` сумма каналов больше 178;
- нет такого пресета.

Значения вне диапазона отклоняет сам PowerShell (`ValidateRange`).

Скрипт сохранён в UTF-8 **с BOM**. Без BOM Windows PowerShell 5.1 неправильно читает кириллицу. Если правите файл, сохраняйте его с BOM.

<!-- nav -->
---

← [HTTP API](api.md) · [Оглавление](README.md) · [Лампа и протокол](device.md) →
<!-- /nav -->
