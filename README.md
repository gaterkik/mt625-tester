# Mt625Tester

Автономная утилита тестирования считывателя бесконтактных карт **MINGTE MT625** (RS-232 / UART, 115200 8N1) под Windows.
Собирается в **один `.exe`** на `.NET Framework 4.6.2` без сторонних DLL — работает на Windows 11 и на стойках Windows 10 (включая x86) без установки .NET 8.

## Скачать
Готовый автономный `Mt625Tester.exe` доступен в разделе [GitHub Releases](https://github.com/gaterkik/mt625-tester/releases).

## Особенности
- **Прямой Win32 Overlapped I/O (`CancelIoEx`)** вместо `System.IO.Ports.SerialPort` — исключает вечное зависание UI на `SerialStream.EndWrite -> WaitOne()` (баг .NET Framework 4.x) и устойчиво работает с USB-COM драйверами (включая FTDI `FTSER2K.SYS`).
- **Поддержка прошивки `MT318-625 V4.031`** — автоматическое дочитывание `BCC` при off-by-one длине ответа `GetVersion`.
- **Режим эмуляции (`--mock` / чекбокс Mock)** с виртуальной картой Mifare 1K и поддержкой имитации старой прошивки (`NAK 03 03` → fallback `Read1`/`Write1`).
- **4 вкладки GUI:**
  1. **Диагностика** — `GetVersion`, `GetCard`, `GetIdCard` (HEX, Dec BE, RevDec LE), цикл опроса, авто-Reopen после 3 таймаутов, счётчики ошибок.
  2. **Сектор (Чтение)** — `CheckKeyA/B`, `ReadNew` с авто-fallback на `Read1(0..2)`, HEX + ASCII дамп.
  3. **Запись (Стенд)** — закрыта чекбоксом-предохранителем; `Write1`, `WriteNew`/fallback и `WriteKey` с обязательной пост-проверкой (`read-after-write`). Запись в Сектор 0 Блок 0 заблокирована.
  4. **Стресс-тест RS-232** — серия опросов с подсчётом таймаутов RX/TX, BCC, Framing, Reopen и RTT (min / avg / max / p95 мс).
- **Справа:** живой TX/RX hex-лог с сохранением в файл.

## Сборка
```powershell
dotnet build Mt625Tester.csproj -c Release -o publish
```
Готовый бинарник появится в `publish\Mt625Tester.exe`.

## Примеры CLI
```powershell
Mt625Tester.exe --list-ports
Mt625Tester.exe --scan
Mt625Tester.exe --check --port COM7
Mt625Tester.exe --check --port COM7 --json
Mt625Tester.exe --read-sector --port COM7 --sector 1 --key FFFFFFFFFFFF
Mt625Tester.exe --stress --port COM7 --cmd card --count 200 --delay 10 --auto-reopen
Mt625Tester.exe --write-block --mock --sector 1 --block 0 --data 00112233445566778899AABBCCDDEEFF --yes
Mt625Tester.exe --self-test
```
> Все команды `--write-*` требуют явного флага `--yes`. Без `--yes` утилита завершается с кодом `2`.
