# OmniXterm

> [English version](README.md) | [Лицензия: Apache-2.0](LICENSE)

**OmniXterm** — быстрый нативный комбайн для управления удаленными сессиями, GPU-терминал и набор сетевых/DevOps-утилит для **Windows 10 (сборка 19041+) и Windows 11 (x64)** без телеметрии.

Написан на **.NET 10 LTS**, **Avalonia UI 11 (Skia GPU)** и нативных Windows API — без Chromium/WebView2 и лишнего расхода памяти.

> **Статус:** Активная разработка (дорожная карта `M0`–`M7` — в `.agent/state/TASK_QUEUE.json`).

## Возможности

### Терминал и рабочее пространство
- **GPU-эмулятор терминала:** Собственный zero-allocation парсер `Span<byte>` (VT100/VT220/xterm-256color/TrueColor 24-bit), четкий рендеринг на HiDPI (100%–200%), шрифтовые лигатуры и поддержка мыши SGR 1006.
- **Буфер истории и поиск:** Scrollback до 1 000 000 строк со сжатым сбросом на диск, инкрементальный поиск (Plain/Regex, `F3`/`Shift+F3`) и движок regex-подсветки логов и сетевых CLI.
- **Гибкий интерфейс:** Вкладки, произвольные рекурсивные сплит-панели, пресеты сетки (1/2/4/6/9), открепление и перенос вкладок между окнами, режим Focus/Zen и защита от случайной многострочной вставки.
- **Автологирование сессий:** Запись в Plain text, Raw ANSI или HTML по шаблонам имен с автоматической маскировкой секретов.
- **Command Palette и темы:** Палитра команд `Ctrl+Shift+P`, нативные темы Fluent Dark/Light/High-Contrast (включая темную рамку окна DWM на Windows 10) и импорт цветовых схем из Windows Terminal / iTerm2.

### Протоколы и удаленный доступ
- **SSH-движок:** Современная криптография по умолчанию (Ed25519, ECDSA, ChaCha20-Poly1305, AES-GCM) с явным включением legacy-шифров на уровне сессии, строгая проверка `known_hosts` (TOFU и защита от MITM), многоступенчатый `ProxyJump`, прокси SOCKS4/5 и HTTP CONNECT, keep-alive и автопереподключение с сохранением истории экрана.
- **Ключи и SSH-агенты:** Генератор и конвертер ключей (OpenSSH, PEM/SEC1, PKCS#8, PuTTY PPK v2/v3), мост к Windows OpenSSH Agent и Pageant, плюс встроенный агент с подтверждением forwarding.
- **Файловый браузер SFTP / SCP / FTP / FTPS:** Боковая панель с автоследованием за директорией терминала (OSC 7), 2-панельный режим, Drag-and-Drop (локально↔удаленно и между двумя серверами), асинхронная очередь передач (пауза, докачка, политики конфликтов) и редактирование удаленных файлов во внешнем редакторе (VS Code, Notepad++) с автосинхронизацией.
- **Нативный RDP и VNC:** Встроенный Windows `mstscax.dll` (NLA/CredSSP, RD Gateway, Smart Sizing, динамический ресайз, проброс буфера/дисков/аудио) и асинхронный клиент VNC (RFB 3.3–3.8, VeNCrypt/TLS, Tight/ZRLE/Hextile).
- **Управляемый X11-сервер (sidecar):** Изолированный X11-процесс с обязательной проверкой SHA-256 бинарника, пер-сессионным `MIT-MAGIC-COOKIE-1`, автопробросом `DISPLAY` и режимами Multiwindow/Windowed/Fullscreen.
- **Локальные оболочки, контейнеры и COM-порты:** Windows ConPTY (PowerShell 7, Windows PowerShell, CMD, Git Bash, автообнаружение WSL2, опциональный портативный BusyBox-w32), интерактивный `docker exec` / `kubectl exec`, Serial/COM (имена устройств из SetupAPI, до 4 Мбит/с, HEX-режим, X/Y/ZMODEM), Telnet (RFC 854 IAC) и опциональный Rsh.

### Сессии, автоматизация и туннели
- **Безлимитное дерево сессий:** Вложенные папки с наследованием настроек, теги, цветовые метки, избранное, история и мгновенный нечеткий поиск (10 000+ сессий).
- **Живая синхронизация и импорт:** Автообновляемый парсер `~/.ssh/config` (`Include`, `Match`, `ProxyJump`) и импорт из PuTTY, `.rdp`, Ansible INI/YAML, CSV/JSON и MXT Sessions (`*.mxtsessions`).
- **Менеджер SSH-туннелей:** Local (`-L`), Remote (`-R`) и Dynamic SOCKS5 (`-D`), цепочки jump-хостов, профили групп, автозапуск, переподключение с backoff и live-метрики трафика и задержки.
- **Multi-Execution:** Зеркалирование ввода и панель отложенной отправки команд (Command Staging Bar) по выбранным панелям или тегам, красная рамка-предупреждение при наличии `prod`/`critical` хостов и подтверждение опасных команд (`rm -rf`, `mkfs`, `dd`, `reboot`, `DROP TABLE` и др.).
- **YAML-макросы и рекордер:** Читаемый YAML DSL (`expect`, `send`, `send_line`, `send_key`, `wait_ms`, `prompt_var`, `send_secret` из Vault), запись действий из терминала, привязка к `OnConnect` и горячим клавишам.

### Встроенные сетевые серверы (безопасные по умолчанию)
- **Демоны:** HTTP/HTTPS файловый сервер, SFTP, FTP/FTPS, TFTP, TCP/UDP Echo & Sink, Iperf-совместимый бенчмарк-сервер и локальный Cron-планировщик.
- **Защита из коробки:** Привязка к `127.0.0.1` и режим `Read-Only` по умолчанию, автовыключение по таймеру (TTL), одноразовые учетные данные, защита от path traversal и живой журнал подключений.

### Сетевые и системные утилиты
- Асинхронный сканер портов и подсетей IPv4/IPv6 CIDR (сбор баннеров, PTR/DNS, экспорт CSV/JSON).
- Инспектор TLS/SSL-сертификатов (полная цепочка, SAN, шифр, срок действия, экспорт PEM, ошибки валидации).
- Инструмент сравнения и слияния текстов (Diff & Merge) с интеграцией в SFTP-браузер.
- Виртуализированный Hex-просмотрщик для файлов 4+ ГБ, форматтеры JSON/YAML/Base64/Hash/JWT и опциональная обертка захвата пакетов (`tshark`).

### Безопасность, портативность и корпоративный режим
- **Раздельное хранение:** Чистый `sessions.yaml` без секретов (удобно хранить в Git) + зашифрованный `vault.oxv` (**Argon2id + AES-256-GCM** с проверкой AAD, опциональная разблокировка через Windows DPAPI / Windows Hello, автоблокировка по простою и блокировке экрана, затирание памяти и автоочистка буфера обмена).
- **Внешние провайдеры секретов:** Встроенный Vault, Windows Credential Manager, KeePassXC (`.kdbx` v4) и внешний CLI-хук (1Password, Bitwarden, HashiCorp Vault).
- **Ноль телеметрии и Portable-режим:** Никаких фоновых сетевых запросов; наличие файла `portable.marker` рядом с `OmniXterm.exe` переносит все данные в `./data/`.
- **Customizer CLI (`OmniXterm.Customizer`):** Сборка брендированных портативных дистрибутивов с read-only пресетами сессий и политиками ограничений (`policy.json`).

## Архитектура и требования
- **ОС:** Windows 10 (сборка 19041 / 2004+) или Windows 11 x64
- **SDK:** .NET 10 LTS SDK (`net10.0-windows10.0.19041.0` / `net10.0`)
- **Лицензия:** [Apache-2.0](LICENSE)
- **Структура:** Модульная Clean Architecture (`Contracts` -> `Core` / `Terminal.Core` -> `Protocols.*` / `Servers` / `Tools` -> `UI` / `Customizer`) с контролем границ через `NetArchTest` и 5-уровневым тестированием (Unit, Headless Avalonia UI, Docker-стенд протоколов, Anti-Stub Gate, FlaUI E2E).

```powershell
dotnet build OmniXterm.sln --configuration Release
dotnet test OmniXterm.sln --configuration Release
```