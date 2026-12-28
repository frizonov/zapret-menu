# Zapret Menu

<p align="center">
  <img src="https://img.shields.io/github/v/release/frizonov/zapret-menu?style=for-the-badge&color=FFB4AB&labelColor=211F26" alt="Release" />
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?style=for-the-badge&logo=windows&logoColor=white&labelColor=211F26" alt="Windows" />
  <img src="https://img.shields.io/badge/C%23%20%2F%20WPF-.NET%204.x-512BD4?style=for-the-badge&labelColor=211F26" alt="C# WPF" />
  <img src="https://img.shields.io/github/license/frizonov/zapret-menu?style=for-the-badge&color=8CE0B3&labelColor=211F26" alt="License" />
</p>

> **Поддерживает Zapret 2.0 (`winws2.exe`, `lua/`, `YouTube WS`) и Zapret 1.x (`winws.exe`).**

<p align="center">
  <img src="assets/preview.png" alt="Zapret Menu — Dark" width="320" />
  &nbsp;&nbsp;
  <img src="assets/preview-light.png" alt="Zapret Menu — Light" width="320" />
</p>

Минималистичный трей-флайаут в стиле **Material You Coral (Тёмная и Светлая темы)** для [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) (включая **v2.0.0+**) — без консольных окон, без Python и без сторонних зависимостей, с автоподбором лучшего профиля в один клик.

## Скачать

Готовый `ZapretMenu.exe` можно скачать на странице [Releases](https://github.com/frizonov/zapret-menu/releases/latest) — установка не требуется, просто запусти от имени администратора (запросит UAC автоматически).

## Возможности

- **Material You Coral UI (тёмная и светлая темы)** — скруглённый WPF-флайаут с мягкой тенью, тонким скроллбаром, pill-кнопками и мгновенным переключением `☀ / ☾` (тема сохраняется автоматически).
- **Автоподбор лучшего профиля** — тестирует все `*.bat` конфиги из выбранной папки `zapret` на Discord, YouTube, Google и Cloudflare (TLS 1.2 / TLS 1.3), сортирует по результату и пингу и сразу применяет лучший.
- **Совместимость с Zapret 2.0 и 1.x** — автоматически определяет `bin\winws2.exe` (и старый `bin\winws.exe`), подхватывает `lua\` и настройки `YouTube WS`, ищет папку `zapret*` на рабочем столе и даёт выбрать любую папку прямо из меню (`v2.0.0`).
- **Автозапуск с правами администратора** — встроенная кнопка включения/отключения автозапуска через Планировщик Windows (тихий старт в трей без окна UAC).
- **Проверка обновлений** — тихо проверяет свежие релизы `Flowseal/zapret-discord-youtube` в фоне и ненавязчиво предлагает скачать.

## Сборка из исходников (Windows 10 / 11)

Компилируется встроенным в Windows компилятором `.NET Framework 4.x`:

```bat
build.bat
```

На выходе получится один файл `ZapretMenu.exe` (~60 КБ).

