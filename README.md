# Jellyfin Plugin: TMDb Image Unblock

**RU** · [English below](#english)

Плагин для Jellyfin, который чинит пустые и «зависающие» обложки TMDb, когда провайдер замедляет `image.tmdb.org` по SNI (картинки с этого хоста не грузятся или обрываются, а остальной интернет работает).

## Что делает

- Запросы к `image.tmdb.org` внутри Jellyfin идут с подменённым именем в TLS-рукопожатии (SNI), за счёт чего провайдерский троттлинг не срабатывает. Адреса CDN берутся из DNS плюс запасной список.
- В стандартном диалоге **«Поиск изображений»** (Search images) миниатюры TMDb отдаются через сам сервер Jellyfin, а при выборе картинки ссылка возвращается к оригинальной, и Jellyfin скачивает её уже с подменённым SNI.
- Эндпоинты: `GET /TmdbUnblock/t/p/{size}/{file}` и `GET /TmdbUnblock/Image?src=...` (анонимные, только для картинок TMDb), `GET /TmdbUnblock/Test` (только администратор).

## Совместимость

| Версия плагина | Jellyfin | .NET |
|---|---|---|
| 1.0.0.0 | 12.4.0 (`targetAbi` 12.4.0.0) | net10.0 |

Для другой версии Jellyfin пересоберите плагин: поменяйте `TargetFramework` и версию пакета `Jellyfin.Controller` в `.csproj`. На 10.11.x проект собирался с `net9.0` и `Jellyfin.Controller 10.11.8`.

> **Важно:** при крупном обновлении Jellyfin папка плагинов может очищаться. После обновления проверьте Dashboard → Plugins и при необходимости переустановите плагин.

## Установка

1. Скачайте архив из Releases (или соберите сами, см. ниже).
2. Распакуйте его в папку `plugins/TMDb Image Unblock_1.0.0.0/` каталога данных Jellyfin (на Windows: `C:\ProgramData\Jellyfin\Server\plugins\`). В папке должны лежать `Jellyfin.Plugin.TmdbUnblock.dll` и `meta.json`.
3. Если Jellyfin работает как служба Windows от `NETWORK SERVICE`, выдайте этой учётной записи право на изменение папки плагина, иначе Jellyfin не сможет записать `meta.json`:
   ```
   icacls "C:\ProgramData\Jellyfin\Server\plugins\TMDb Image Unblock_1.0.0.0" /grant "*S-1-5-20:(OI)(CI)M" /T
   ```
4. Перезапустите Jellyfin. В логе должна появиться строка `Loaded plugin: "TMDb Image Unblock"`.

## Сборка

```
dotnet build Jellyfin.Plugin.TmdbUnblock -c Release
```

Результат: `Jellyfin.Plugin.TmdbUnblock/bin/Release/net10.0/Jellyfin.Plugin.TmdbUnblock.dll`. Файл `meta.json` создайте по образцу из архива релиза (поля `name`, `guid`, `version`, `targetAbi`).

## Настройки

Dashboard → Plugins → TMDb Image Unblock:

| Параметр | По умолчанию | Описание |
|---|---|---|
| Включён | да | Подмена SNI для `image.tmdb.org` |
| Миниатюры через сервер | да | Перенаправлять превью в диалоге поиска изображений |
| Имена SNI | `www.microsoft.com, www.apple.com, www.cloudflare.com` | Что подставлять в рукопожатие, по очереди |
| Запасные IP | несколько адресов CDN | Пробуются в дополнение к ответу DNS |
| Адрес сервера для ссылок | пусто | Пусто = определяется по запросу, пример `http://192.168.1.10:8096` |

Проверка сертификата CDN при подмене SNI отключена: имя в сертификате не совпадёт с подставленным SNI. Плагин ходит только за публичными картинками TMDb.

---

## English

Jellyfin plugin that fixes blank or stalled TMDb posters when an ISP throttles `image.tmdb.org` based on the TLS SNI.

- Requests to `image.tmdb.org` are made with a substituted SNI (configurable), trying DNS results plus a fallback IP list.
- The stock **Search images** dialog works: TMDb thumbnails are served through the Jellyfin server, and the selected URL is mapped back to the original before download.
- Endpoints: `GET /TmdbUnblock/t/p/{size}/{file}`, `GET /TmdbUnblock/Image?src=...` (anonymous, TMDb images only), `GET /TmdbUnblock/Test` (admin only).
- Built for Jellyfin 12.4.0 (`net10.0`, `Jellyfin.Controller 12.4.0`). Rebuild for other versions by changing `TargetFramework` and the package version in the `.csproj`.
- Install: put the DLL and `meta.json` into `plugins/TMDb Image Unblock_1.0.0.0/`, make sure the service account can write to that folder, restart Jellyfin.
- Note: the CDN certificate is not validated when the SNI is substituted. Only public TMDb images are fetched.
