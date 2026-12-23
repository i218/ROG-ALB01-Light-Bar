# Лампа и протокол управления

Здесь записано, что удалось выяснить о лампе, когда DisplayWidget Center (DWC) разбирали, чтобы управлять ею без него. Сведения получены из DLL и сборок DWC и проверены на одной конкретной лампе с прошивкой ADLA3-AR32-0104. С другими прошивками поведение может отличаться.

## Устройство

| | |
|---|---|
| Название | ROG Aura Monitor Light Bar |
| Модель | ALB01 |
| USB | VID `0x0B05` (ASUSTeK), PID `0x1AC8` |
| Прошивка | ADLA3-AR32-0104 (bootloader 6K7732BT20200827) |
| Интерфейсы | `MI_00` — WinUSB; `MI_02` — HID, vendor-defined, Report ID `0xEC` (236) |

Лампа управляется по USB через HID-интерфейс `MI_02`. Монитор для этого не нужен: команды DDC/CI тут не участвуют.

Светят две независимые части:
- **белый свет**: два канала светодиодов, холодный 6500 K и тёплый 2700 K;
- **RGB-полоса**: встроенные эффекты, которые лампа анимирует сама.

## ScreenLightBarHid.dll

Нативная 32-битная DLL из `C:\Program Files (x86)\ASUS\DisplayWidgetCenter\`. Через неё работает сам DWC. Внутри она открывает HID-устройство через SetupAPI и пишет отчёты через `HidD_SetOutputReport`.

- Только x86. Загрузить её в 64-битный процесс нельзя.
- Соглашение о вызовах `cdecl`, строки — `wchar_t*` (UTF-16).
- Зависит от VC++ 2015–2022 x86 (`msvcp140.dll`, `vcruntime140.dll`).
- Первый аргумент почти всех функций — серийный номер лампы.
- Код возврата `0` — успех. Пока не вызвана `SLB_EnumDevices`, остальные функции возвращают `2`.

### Используемые функции

```c
int SLB_EnumDevices(DeviceInfo** devices, int vid, int pid, int* count);
int SLB_SetCtLight (const wchar_t* sn, uint8_t ct6500K, uint8_t ct2700K);
int SLB_GetCtLight (const wchar_t* sn, uint8_t* ct6500K, uint8_t* ct2700K);
int SLB_GetRgbLight(const wchar_t* sn, uint8_t* r, uint8_t* g, uint8_t* b);
int SLB_GetRgbEffectID(const wchar_t* sn, uint8_t* effectId);
int SLB_GetOverPowerState(const wchar_t* sn, uint8_t* overPower);
int SLB_SetRgbEffectStatic (const wchar_t* sn, uint8_t r, uint8_t g, uint8_t b);
int SLB_SetRgbEffectBreath (const wchar_t* sn, uint8_t r, uint8_t g, uint8_t b);
int SLB_SetRgbEffectStrobe (const wchar_t* sn, uint8_t r, uint8_t g, uint8_t b);
int SLB_SetRgbEffectCycle  (const wchar_t* sn);
int SLB_SetRgbEffectRainbow(const wchar_t* sn);
```

### Перечисление устройств

Вызов идёт в два шага:
1. `SLB_EnumDevices(NULL, 0x0B05, 0x1AC8, &n)` возвращает в `n` число ламп.
2. Выделить `n` буферов по `sizeof(DeviceInfo)`, передать массив указателей на них и вызвать ещё раз.

```c
#pragma pack(push, 1)
typedef struct {
    wchar_t DevicePath[256];
    wchar_t ProductName[256];       // "ROG Aura Monitor Light Bar"
    wchar_t ModelName[256];         // "ALB01"
    wchar_t Manufacturer[256];
    wchar_t SerialNumber[256];
    wchar_t BootloaderVersion[256];
    wchar_t FirmwareVersion[256];   // "ADLA3-AR32-0104"
    uint8_t ReportId;               // 0xEC
} DeviceInfo;                       // 3585 байт
#pragma pack(pop)
```

### Остальные экспорты

В DLL есть и другие функции. Они найдены в таблице экспорта, но LightBar их не использует, и их сигнатуры не проверялись:

`SLB_SetRgbLight`, `SLB_SetCtSwMode`, `SLB_SetRgbSwMode`, `SLB_SetSwModeLight` (программный режим, эффект 255), `SLB_ClickPowerButton`, `SLB_HoldPowerButton`, `SLB_ClickRollButton`, `SLB_HoldRollButton` (эмуляция кнопок и колеса на лампе), `SLB_GetFirmwareVersion` и другие функции версий, `SLB_ReadCommand`, `SLB_WriteCommand` (сырые отчёты).

## Белый свет

Каналы принимают значения 0–255, но DWC ограничивает их сумму 70 % мощности: `floor(0.7 × 255) = 178`. LightBar держит тот же лимит. Ядро отклоняет команду с суммой больше 178 (`SetWhiteChannels`, `/api/white` с `cold`/`warm`). Выше этого лимита лампу не проверяли, и проверять не стоит.

Пересчёт яркости и температуры повторяет `ComputeCtValues` из DWC (гамма 1, усиление 1):

```
total = яркость% × 0.7 / 100 × 255
cold  = total × (K − 2700) / 3800      // канал 6500K
warm  = total − cold                   // канал 2700K
каналы = целая часть (отбрасывается дробь)
```

| Яркость | K | cold (6500K) | warm (2700K) |
|---|---|---|---|
| 100 % | 6500 | 178 | 0 |
| 100 % | 5050 | 110 | 68 |
| 100 % | 2700 | 0 | 178 |
| 40 % | 3500 | 15 | 56 |
| 30 % | 4000 | 18 | 35 |
| 20 % | 5000 | 21 | 14 |
| 10 % | 2700 | 0 | 17 |

Обратный пересчёт (`ChannelsToWhite`) приблизительный: из-за отбрасывания дроби 5050 K читается как ~5048 K.

### Перегрузка по питанию

`SLB_GetOverPowerState` возвращает ненулевое значение, когда лампа сообщает о перегрузке. В этом состоянии DWC не даёт увеличивать яркость. На проверенной лампе значение всегда было 0. LightBar показывает его в `lightbar.ps1 status`, но яркость по нему не ограничивает.

## RGB

| ID | Эффект | Цвет | Функция |
|---|---|---|---|
| 0 | Off | — | (нет отдельной функции) |
| 1 | Static | да | `SLB_SetRgbEffectStatic` |
| 2 | Breath | да | `SLB_SetRgbEffectBreath` |
| 3 | Strobe | да | `SLB_SetRgbEffectStrobe` |
| 4 | Cycle | нет | `SLB_SetRgbEffectCycle` |
| 5 | Rainbow | нет | `SLB_SetRgbEffectRainbow` |
| 255 | Software | — | программный режим (не используется) |

**Выключение RGB.** Отдельной команды нет. DWC выключает RGB эффектом «Dark», то есть `Static 0,0,0`, и LightBar делает так же. Поэтому выключенный RGB читается как `Static 0,0,0`.

**Порядок команд.** Лампа показывает новый RGB, только если перед ним пришла команда белого света (`SLB_SetCtLight`). Если отправить RGB без белого перед ним, функция вернёт успех, но полоса не загорится. Так делает и DWC: перед RGB он заново отправляет текущий белый. В LightBar это зашито в ядро: `SetRgb` читает белый и отправляет его повторно, а `Apply` и `FadeTo` всегда шлют сначала белый, затем RGB. Проверено, в том числе при белом на максимуме.

## Скорость

Замеры через DLL на этой лампе:

| Операция | Время |
|---|---|
| `SLB_SetCtLight` | ~3.4 мс |
| белый + RGB | ~6 мс |
| полное чтение состояния (3 запроса) | ~48 мс |

Поэтому плавный переход шлёт шаги каждые 12 мс, а окно не перечитывает лампу после каждого движения ползунка.

## Плавные переходы

Лампа сама плавно не переходит, поэтому переходы делает `FadeTo`:
- шаг 12 мс, плавный старт и финиш (smoothstep);
- интерполяция в перцептивной шкале (гамма 2.2), чтобы угасание выглядело равномерным для глаза, а не «резко темнеет, потом долго тлеет»;
- каждый шаг: белый, затем, если меняется, статичный цвет RGB;
- анимированный эффект на старте «замораживается» в статичный цвет, а целевой анимированный эффект включается в конце;
- в конце отправляется точное целевое состояние.

На лампе переходы по 350 мс заняли 408–435 мс и закончились точно в целевом состоянии.

## Другие способы управления, которые не используются

- **Aura SDK (Armoury Crate, COM `aura.sdk.1`).** LightingService видит лампу как `Display_AURA32` (тип `0x31000`, 4 светодиода). Команды через SDK видимого эффекта не дали, а `SwitchMode()` выполнялся около 50 с. Этот путь отброшен.
- **DDC/CI.** Мониторы здесь не ASUS. Лампа подключена к компьютеру отдельно, по USB, и монитор в управлении ею не участвует.
- **Прямые HID-отчёты.** Возможны (интерфейс `MI_02`, отчёт `0xEC`), но формат команд не разбирался: DLL уже делает это правильно.

## Конфликты

Лампой одновременно может управлять несколько программ: DWC, Armoury Crate (Aura), LightBar.exe, `lightbar.ps1`. Каждая из них будет перезаписывать команды остальных. Чтобы этого не было, DWC можно удалить: LightBar берёт из него только DLL, которая лежит в репозитории.

<!-- nav -->
---

← [Командная строка](cli.md) · [Оглавление](README.md) · [Устройство кода и сборка](architecture.md) →
<!-- /nav -->
