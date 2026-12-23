# LightBar

Управление лампой **ROG Aura Monitor Light Bar** (ALB01, USB `0B05:1AC8`) без DisplayWidget Center и Armoury Crate.

- окно с яркостью, температурой, RGB-эффектами и пресетами;
- иконка в трее (можно отключить);
- плавное включение, выключение и смена пресетов;
- лампа гаснет при блокировке и сне компьютера и загорается обратно (отключается в настройках);
- автозапуск вместе с Windows;
- командная строка `lightbar.ps1`;
- локальный HTTP API с ключами доступа.

## Быстрый старт

```powershell
.\build.ps1        # собрать LightBar.exe (x86); нужен только .NET Framework 4, он есть в Windows
.\LightBar.exe     # окно; с /tray — сразу в трей
```

Рядом с `LightBar.exe` должна лежать `ScreenLightBarHid.dll`: 32-битная DLL ASUS из DisplayWidget Center. Она есть в репозитории.

```powershell
.\lightbar.ps1 status
.\lightbar.ps1 preset Ночь
```

```powershell
$h = @{ Authorization = "Bearer $env:LIGHTBAR_KEY" }
Invoke-RestMethod http://127.0.0.1:47370/api/toggle -Method Post -Headers $h
```

## Документация

Начните с [оглавления](docs/README.md). Документация лежит в `docs/` и готова к публикации в вики репозитория: `.\tools\wiki.ps1 publish` (см. [устройство кода](docs/architecture.md#документация-и-вики)).

| | |
|---|---|
| [Руководство пользователя](docs/user-guide.md) | окно, трей, пресеты, автоматика, настройки, `settings.json`, неполадки |
| [HTTP API](docs/api.md) | ключи, безопасность, все команды, ошибки, примеры для PowerShell, curl, AutoHotkey, Python |
| [Командная строка](docs/cli.md) | `lightbar.ps1` |
| [Лампа и протокол](docs/device.md) | USB, функции DLL, формула белого, особенности RGB, замеры |
| [Устройство кода и сборка](docs/architecture.md) | файлы, слои, потоки, сборка, ограничения C# 5 |
