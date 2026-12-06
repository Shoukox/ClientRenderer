# ClientRenderer: заметки для ИИ-агентов

Воркер распределённого рендера osu!-реплеев в видео (data plane). Пользовательская документация лежит в `README.md`:
архитектура, таблица эндпоинтов сервера, содержимое `settings/`, инструкции по релизу. Здесь описано то, чего
из README и кода быстро не понять.

Связанные репозитории (обычно лежат рядом, в `~/Desktop`):

- `SosuWeb`: в нём `SosuWeb.Render`, control plane с очередью, назначением задач, хранением и политикой версий.
  Его `AGENTS.md` описывает серверную сторону контракта.
- `SosuBot`: Telegram-бот, ставит задачи рендера.

## Карта решения (`ClientRenderer.slnx`)

| Проект | TFM | Роль |
|---|---|---|
| `ClientRenderer` | net9.0 | Ядро без UI: `Connection/ServerConnection.cs` (JWT, heartbeat, HTTP API), `Startup/RenderWorker.cs` (цикл задач), `RenderPipeline/` (реплей, beatmapset, скин, `VideoRenderer`, `ThumbnailRenderer`), `Startup/AppStoragePaths.cs`, `Logging/Logger.cs` (статический Serilog). |
| `ClientRenderer.GUI` | net9.0 | Основной продукт. Avalonia 12, MVVM на CommunityToolkit. `Services/RendererService.cs` держит статус и рестарт, а сам рендерер запускает `RendererHost` из ядра. |
| `ClientRenderer.CLI` | net9.0 | Headless-хост для узлов рендера: разбор аргументов, проверка обновления (`AppUpdater` из ядра) и `RendererHost`. Бэкенды скачивает и обновляет так же, как GUI. Выпускается вместе с GUI отдельным Velopack-пакетом (см. «Обновления»). |

Ветка по умолчанию и рабочая: `avalonia`. Ветка `main` старая. Release workflow слушает только `avalonia`.

## Цикл задачи

`RenderWorker.RunAsync` → `VideoRenderer.RenderVideo` идут строго в таком порядке:

1. В простое проверить обновления (запрос сервера или раз в час, см. «Обновления»).
2. `get-next-render-job`: `ServerConnection` опрашивает каждые 2 с, `RenderWorker` добавляет паузу 5 с.
   Ответ 409 «рендерер занят» с `jobId` значит, что сервер уже назначил этому рендереру задачу, а клиент о ней не
   знает (потерялся ответ, перезапуск посреди задачи). `GetNextRenderJob` подхватывает её, если она не завершена и
   назначена этому рендереру, а если её не прочитать, возвращает в очередь (`failure`, `rerender=true`,
   `returned_to_queue`).
3. Проверить, что задача всё ещё наша, и запустить монитор владения задачей (`RenderWorker.CheckOwnershipAsync`,
   опрос `get-render-job-info` каждые 2 с, термин в `CONTEXT.md`).
4. Скачать реплей, выбрать бэкенд (`RenderBackends.For`), скачать beatmapset и скин.
5. `IRenderBackend.RenderAsync`: бэкенд пишет свой конфиг, запускает процесс и кладёт видео в `info.VideoPath`.
6. Отправить видео чанками по 5 MiB, затем превью (ошибки глотаются), длительность через ffprobe,
   метаданные (ошибки глотаются) и `finish-rendering`.

Неочевидное:

- Бэкенды лежат в `RenderPipeline/Backends/`: `DanserBackend` и `ExperimentalRendererBackend` за интерфейсом
  `IRenderBackend`. Аргументы командной строки, разбор прогресса, проверка успеха, сохранение логов и перенос видео
  живут в адаптере. Пути и конфиги бэкендов лежат рядом: `Backends/Danser/` (`DanserGo`, правка
  `danser/settings/default.json`) и `Backends/Experimental/` (`osu-replay-viewer-continued`, форк Shoukox, все режимы
  игры). Раньше это были отдельные проекты-обёртки. Не ветвись по бэкенду в пайплайне: если стадии нужно
  что-то своё от бэкенда, добавь это в `IRenderBackend` (как `NeedsArchives`: нужны ли `.osz`/`.osk`).
- Внешние инструменты (термин в `CONTEXT.md`: danser-go, experimental renderer, ffmpeg, ffprobe) запускаются только
  через `RenderPipeline/Tools/ToolProcess.RunAsync`: захват stdout/stderr, таймаут и отмена с завершением всего
  дерева процессов. Что запускать, описывает `ExternalTool` (файл, рабочая папка, папка библиотек), готовые
  описания даёт `ExternalTools`. На Linux `ExternalTool` сам ставит папку библиотек первой в `LD_LIBRARY_PATH`, если
  она существует. Новый инструмент добавляй описанием в `ExternalTools`, а не своим `Process`.
- Бэкенд выбирает только `RenderBackends.For`: experimental, если `UseExperimentalRenderer`, `UseAutoPlay` или
  реплей не osu!standard, иначе danser-go. Выбор идёт после скачивания реплея, потому что нужен его режим.
- `SkinsDownloader` перезаписывает `RenderSettings.Encoder` локальным энкодером (`ChosenRenderingEncoder`).
  Энкодер из задачи сервера игнорируется.
- Скины хранит `RenderPipeline/Skins/LocalSkinLibrary`: папка `danser/skins/{id}` для danser и архив
  `downloads/skins/{id}.osk` для experimental renderer. Установка атомарная (`StagedInstall`), поэтому существующая
  папка скина всегда полная. Скинам, поставленным до этого, архив собирается из папки один раз.
- `StagedInstall` — единственный способ превратить архив в папку (бэкенды, карты, скины): распаковка рядом с целью,
  проверка содержимого, переименование. Не распаковывай архивы прямо в итоговую папку.
- О провале задачи сервер узнаёт только из `RenderWorker.ReportFailureAsync`, ровно один раз и с `rerender: false`.
  В очередь (`rerender: true`) клиент возвращает задачу только в двух случаях: воркер остановили посреди задачи
  (выход, перезапуск: `renderer_stopped`) и непрочитанная задача из 409 (`returned_to_queue`). Стадии и бэкенды `Failure` не вызывают и `bool` не возвращают: они
  бросают `RenderJobFailedException` с причиной из `RenderFailureReasons`, а любое другое исключение уходит на сервер
  со своим `Message`. SosuBot сопоставляет причины `beatmap_not_found` и `ruleset` и показывает пользователю перевод,
  остальные причины выводит как есть, поэтому существующие строки не переписывай. Если сервер к этому моменту
  отменил задачу или забрал её (вернул в очередь после пропущенных heartbeat, закрыл как Stuck, назначил другому),
  провал не отправляется, а монитор владения уже остановил рендер. `OperationCanceledException`, если не останавливается сам воркер,
  тоже считается провалом (например, таймаут HTTP). Упавший бэкенд уже сохранил stdout/stderr в
  `logs/danser_*.log` / `logs/experimental-renderer_*.log`.
- Бэкенд сообщает прогресс через `IProgress<double>`, `VideoRenderer` отправляет последнее значение раз в секунду
  (ошибка отправки рендер не останавливает). Во время скачивания
  карты и загрузки видео прогресс не отправляется, а сервер закрывает задачу со `Stuck` после 10 минут без
  обновлений. Длинные новые этапы должны вызывать `ReportRenderingProgress`. Отрицательный прогресс обозначает
  этап (`RenderProgress.DownloadingReplay` = -2, `DownloadingBeatmap` = -1), SosuBot показывает его текстом.
- Готовое видео называется `{BeatmapHash}.mp4` в каталоге videos и перезаписывается следующей задачей с той же картой.

## Контракт с `SosuWeb.Render`

- Heartbeat уходит каждые 10 с с заголовком `X-Client-Renderer-Version`. Значение берётся из
  `ClientRendererVersion.Current`: `InformationalVersion` **entry assembly** без `+metadata`. Если сервер не
  получает heartbeat 30 с, он считает рендерер offline и возвращает его задачу в очередь.
- Токен обновляется на 90% от `expires_in`.
- Сервер выдаёт задачи только версиям `>= ClientRenderer:LatestVersion` (настройка в SosuWeb), остальным отвечает 426.
  Отсюда следует:
  - Локальные сборки GUI и CLI репортят одну `<Version>` из `Version.props` (его импортируют оба csproj). Если
    она ниже серверной, задач не будет.
- Коды ответов входят в контракт. Политика каждого эндпоинта (повторять ли при временной ошибке, какие коды
  считать ожидаемым отказом, см. `CONTEXT.md`) записана в таблице `Connection/ServerEndpoint.cs`, а применяет её
  только `ServerConnection.SendAsync`. Обработку нового кода от сервера добавляй в таблицу, а не в место вызова.
  Повторяются только временные ошибки (нет ответа, таймаут `HttpClient`, 408, 429, 5xx), не больше 3 попыток
  (кусок видео 5) с паузой 1, 2, 4 с и учётом `Retry-After`. Отмена вызывающего не повторяется и прерывает паузу.
  Heartbeat, опрос задач и прогресс внутри не повторяются: их и так шлёт цикл.
- **Последний кусок видео** повторяется только при ошибке соединения (`RetryRule.BeforeConnecting`): старый сервер
  при повторе последнего куска обнуляет собранное видео. Когда на сервере выкачено идемпотентное собирание видео
  (SosuWeb, `UploadReplayVideofileAsync`), верни `ServerEndpoints.LastVideoChunk` к правилу `VideoChunk`.
- Текст (ник игрока, карта) передавай в query-параметрах через `Uri.EscapeDataString`, не в заголовках: HttpClient
  бросает исключение на не-ASCII в заголовке («Request headers must contain only ASCII characters»), и раньше
  метаданные с кириллицей или японскими названиями молча терялись. `set-renderjob-metadata` берёт
  `player-name`, `map-name`, `duration` из query (сервер с 2026-12; старые серверы читают только заголовки).
- 401 на любом запросе значит, что админ отозвал или сбросил токены: `SendAsync` один раз получает новый токен
  (один на все запросы, что получили 401 одновременно) и повторяет запрос. Второй 401 — ошибка, и тогда
  `SendHeartbeatWorker` запрашивает токен ещё раз, не дожидаясь планового обновления.
- Отменой считается `IsComplete && !IsSuccess && FailureReason == "Cancelled"` (без учёта регистра). Задача наша,
  пока `!IsComplete && RenderingBy == RendererId` (`RendererId` = `client-id` из `renderer-settings.json`).
  Неудачная проверка считается «наша».
- `Models/RenderJob.cs` и `Models/RenderSettings.cs` копируют модели `SosuWeb.Database`, у `RenderSettings` есть
  ещё копия в SosuBot. Новое поле добавляй во все три копии с одинаковым значением по умолчанию и маппь в
  `Helpers/RenderSettingsExtensions.cs`. Для danser нужно ещё поле в `Backends/Danser/DanserConfiguration.cs` и
  запись в `DanserGo.AdjustConfig`. Для experimental renderer нужен класс в `Backends/Experimental/Configuration/`.
- На сервере скин называется `HEX(ASCII(SkinName))`, причём `SkinName` уже содержит `.osk`, а к hex ещё раз
  дописывается `.osk`. Локально каталог скина danser называется первыми 16 hex-символами SHA-256 от имени без
  `.osk` (`LocalSkinLibrary.IdOf`, `HashedSkinName`). `SkinName` всегда равен `default` или заканчивается на `.osk`, на этом держится срез `[..^4]`.

## Пути хранения

Все пути, которые приложение читает или пишет, задаёт только `Startup/AppStoragePaths.cs`: папка данных, файлы
настроек, логи, `error.txt` CLI, видео, загрузки, папки бэкендов (`GetDanserDirectory`,
`GetExperimentalRendererDirectory`), шаблон `default.json` рядом с бинарником и временные файлы. Не собирай путь
от `AppContext.BaseDirectory`, `Path.GetTempPath()` или текущей папки в другом месте. Внутри своей папки бэкенд
строит пути сам (`danser/songs`, `experimental-renderer/ffmpeg`).

- Linux: всё лежит в `$XDG_DATA_HOME/ClientRenderer` или `~/.local/share/ClientRenderer` (`settings/`, `logs/`,
  `videos/`, `downloads/`, `danser/`, `experimental-renderer/`, `settings.json` GUI). AppImage смонтирован read-only.
- Windows: `settings/`, `logs/`, `videos/`, `downloads/`, `danser/`, `experimental-renderer/` лежат в корне
  Velopack-установки (без Velopack в `AppContext.BaseDirectory`). Не клади ничего в `current/`: Velopack заменяет
  эту папку целиком при каждом обновлении (раньше там лежали бэкенды, и карты и скины danser пропадали с каждым
  обновлением). `settings.json` GUI лежит в `%LocalAppData%\ClientRenderer`.
- Debug-сборка держит всё в папке сборки (`AppContext.BaseDirectory`, например `ClientRenderer.GUI/bin/Debug/net9.0`):
  `settings/`, `settings.json` GUI, `logs/`, `videos/`, `downloads/`, `danser/`, `experimental-renderer/`. Поэтому
  локальная сборка не трогает данные установленного приложения, а бэкенды скачивает себе заново. Временные архивы
  бэкендов в любой сборке идут в системную временную папку.
- `ConfigurationLoader` один раз переносит старые `BaseDirectory/settings` на новое место. Если файлов настроек
  нет, он создаёт заготовки и бросает `InvalidOperationException` («Set up the app»).

## Бэкенды рендера

- Готовность бэкендов (термин в `CONTEXT.md`) обеспечивает только `RenderPipeline/Backends/Installation/BackendReadiness`:
  `EnsureReadyAsync` перед работой (ставит недостающие бэкенды, первый запуск danser, учётные данные osu! для danser,
  предпочтение GPU) и `UpdateExperimentalRendererAsync` в простое. Его вызывает `Startup/RendererHost`, общий для GUI
  и CLI: загрузка настроек, готовность бэкендов, DI, токен, `RenderWorker`. Хосты сами бэкенды не трогают.
- Оба бэкенда ставятся через `StagedInstall`: архив распаковывается рядом с целевой папкой, проверяется наличие
  исполняемого файла, затем папки меняются переименованием. Оборванная установка оставляет прежнюю как была.
  Переустановка danser сохраняет `songs/`, `skins/`, `replays/`, `videos/`, `screenshots/`.
- danser-go закреплён на версии `0.11.0` (константы в `BackendReadiness`). Если его нет, хост скачивает архив. `danser/settings/default.json` создаёт сам danser при первом запуске, а перед каждой задачей
  `DanserGo.AdjustConfig` переписывает в нём выбранные ключи. Если файла нет, `DanserFirstRun` (часть готовности
  бэкендов) запускает danser, ждёт файл до 30 с, останавливает danser и заменяет файл шаблоном
  `ClientRenderer.GUI/Assets/default.json`, если он лежит рядом с приложением (в output GUI он есть, у CLI нет).
- Качество danser задаёт `DanserGo.AdjustConfig`: постоянное качество (`crf`/`cq`), битрейт в этих режимах danser не
  читает. Ключи должны совпадать с `app/settings/recording*.go` версии danser: у NVENC это `CQ`, неизвестный ключ danser
  молча игнорирует и берёт значение из шаблона.
- Цвета карты (`BeatmapColors`) danser 0.11.0 берёт с ошибкой: `SliderBorder` и другие цвета из `[Colours]` он считает
  комбо-цветами. Исправлено в danser 0.12.0.
- Процесс бэкенда останавливается через 2000 с. Столько же SosuBot ждёт рендер в 1080p (`RenderLimits.Timeout`), поэтому
  меняй таймауты вместе.
- Experimental renderer берётся из latest release `Shoukox/osu-replay-viewer-continued`. Проверка идёт на старте и
  не чаще раза в час в простое. Установленная версия записана в маркер `.renderer-version`, запасная версия `0.9.4`.
  Если GitHub недоступен, остаётся уже установленная версия.
- ffmpeg/ffprobe берутся из каталога experimental renderer (`ExperimentalRenderer.FfmpegPath` / `FfprobePath`).
  Путь к библиотекам ffmpeg на Linux выставляет `ExternalTool` (для danser — `danser/ffmpeg`, для ffmpeg/ffprobe —
  `experimental-renderer/ffmpeg`). Сам experimental renderer находит их через свой конфиг (`LibrariesPath`).
- На Windows `WindowsGpuPreferenceHelper` прописывает бэкендам и ffmpeg предпочтение дискретной GPU.
- Сон блокирует только `Helpers/SleepBlocker.Shared`: удержания считаются, сон разрешается, когда отпущено последнее.
  Держат его рендер задачи (`RenderWorker`) и настройка GUI «Блокировать сон» (`KeepAwakeSetting`). Windows:
  `SetThreadExecutionState` на отдельном потоке (состояние принадлежит потоку, а `await` меняет поток). Linux: дочерний
  `systemd-inhibit --what=sleep:idle … sleep infinity`; без systemd-inhibit блокировка не работает, и настройка это
  показывает.

## GUI

- Включены compiled bindings (`AvaloniaUseCompiledBindingsByDefault`), поэтому каждому view нужен `x:DataType`.
- Локализация лежит в `Services/Localization/Strings.resx` / `.de.resx` / `.ru.resx`. В XAML строка берётся как
  `{Binding Source={x:Static app:App.Localizer}, Path=[Key]}`, в коде как `App.Localizer["Key"]`. Отсутствующий
  ключ молча возвращает сам ключ и сборку не ломает, поэтому новые ключи добавляй во все три файла.
- `RendererService` и `UpdateService` синглтоны (`.Instance`).
- Всё, что может прервать рендер (крестик окна, выход из трея, перезапуск приложения и сервиса), сначала спрашивает
  `Services/RenderInterruption.ConfirmAsync`: без рендера сразу да, во время рендера диалог. Потом
  `RendererService.StopAsync`, и воркер возвращает задачу в очередь. Окно закрывается по схеме «отменить закрытие,
  спросить, закрыть снова», не блокируй UI-поток `.Result`. Выключение Windows не блокируется. Перезапуск
  приложения стартует новый процесс только после успешного `TryShutdown`.
- Страница Renderers показывает сервер (хост из `ServerUrl`) и список онлайн-рендереров из открытого
  `GET render/get-online-renderers` (`Connection/OnlineRenderers`, без токена, работает и при остановленном
  рендерере). Свой рендерер узнаётся по id, который `RendererHost` сообщает через `RendererHostObserver.Connected`.
- Кнопка очистки в настройках удаляет всё содержимое `downloads/` (`Startup/DownloadsCleanup`): реплеи и архивы
  `.osz`/`.osk` снова скачиваются или собираются при надобности. Во время рендера кнопка отказывает: задача читает
  эти файлы. Занятые файлы пропускаются и считаются.
- Окно одно на систему (`SingleInstanceManager`, named pipe). С аргументом `--startup` приложение стартует
  свёрнутым в трей.
- Папки и файлы для пользователя открывает только `Helpers/ShellOpener.TryOpen`: Explorer или приложение файла на
  Windows (без ассоциации `.json` открывается в Notepad), `xdg-open` на Linux. Он не бросает исключений: исключение
  из команды кнопки (`[RelayCommand]`) роняет приложение, обработчика на диспетчере нет.
- `DefaultEncoder` и `ServerUrl` меняются только в `settings.json` GUI (кнопка на странице статуса). Дождаться,
  пока редактор закроется, нельзя: `xdg-open` и упакованный Notepad возвращаются сразу. Поэтому
  `Configuration/SettingsFileWatcher` следит за файлом, а когда его сохраняют с новыми корректными значениями,
  применяет их и перезапускает приложение. Невалидный JSON пропускается.
- Перезапуск приложения (`ApplicationRestartHelper`) из AppImage стартует сам `$APPIMAGE`, а не бинарник из его
  временного монтирования, и убирает `--startup`, чтобы окно не вернулось скрытым в трей.
- «Перезапустить сервис рендера» ждёт подключения не дольше 30 с (`RendererService.RestartAsync`): при недоступном
  сервере статус остаётся «Запуск» бесконечно. Если время вышло, кнопка показывает «…».

## Обновления

- Обновления самого приложения делает только `Startup/AppUpdater.Shared` (Velopack, `GithubSource` на
  `Shoukox/ClientRenderer`), одна проверка за раз на процесс. Его вызывают CLI при старте, GUI при старте и по
  кнопке (`GUI/Services/UpdateService.cs` только передаёт переведённые строки) и `RenderWorker` в простое.
  Обновление никогда не прерывает задачу: найденное во время рендера скачивается (`Deferred`), а `RenderWorker`
  ставит его сразу после окончания задачи. Источник подменяется в тестах через `IAppUpdateSource`.
- Без установки через Velopack (`IsInstalled == false`, в том числе при `dotnet run`) обновления пропускаются.
- GUI: `packId` = `SosuBot.ClientRenderer`, каналы `win` и `linux`. CLI: `packId` = `SosuBot.ClientRenderer.CLI`,
  каналы `win-cli` и `linux-cli`, self-contained. Оба пакета лежат в одном GitHub Release. Канал в коде не указан:
  `UpdateManager` берёт тот, с которым пакет собран. Если сменить `packId` или канал, установленные клиенты
  перестанут обновляться.
- Каналы CLI не могут совпадать с каналами GUI: Velopack называет файлы фида только по каналу
  (`releases.<канал>.json`, `assets.<канал>.json`), и CLI перезаписал бы фид GUI. Свой `packId` нужен, чтобы на
  Windows CLI не ставился в папку GUI (`%LocalAppData%\SosuBot.ClientRenderer`). `scripts/publish-cli-release.ps1`
  отказывается собирать в каналах `win`/`linux` и проверяет, что имена файлов не совпадают с файлами GUI.
- После самообновления процесс перезапускается новым процессом. Под systemd узлу нужен `Restart=always` и
  `KillSignal=SIGINT` (`Console.CancelKeyPress` ловит только SIGINT), см. README.

## Сборка и релиз

- Сборка: `dotnet build ClientRenderer.slnx -c Release`. Она проходит с несколькими ожидаемыми предупреждениями
  (`Microsoft.Extensions.DependencyInjection` 11 официально не поддерживает net9.0, CA1416, CS0219).
- Тесты: `dotnet test ClientRenderer.slnx -c Release` (xunit, `tests/ClientRenderer.Tests`, net9.0). Пока покрыты
  бэкенды рендера: выбор (`RenderBackends.For`), аргументы и разбор прогресса адаптеров (internal, видны тестам через
  `InternalsVisibleTo`) и `ToolProcess` на настоящем `cmd`/`sh`, внешние инструменты (`ExternalToolTests`:
  `LD_LIBRARY_PATH`, ffprobe и первый запуск danser на скриптах-заглушках), готовность бэкендов
  (`BackendReadinessTests`: поддельный GitHub и установка во временную папку), а также исход задачи в `RenderWorker`
  (`RenderWorkerTests` с поддельным сервером и рендерером), хранилище карт во временной папке и выбор зеркала с
  поддельными зеркалами и медленными потоками (`BeatmapsetMirrorsTests`), политики эндпоинтов `ServerConnection`
  (`ServerConnectionTests`: поддельный `HttpMessageHandler` и `TimeProvider` через internal-конструктор, без
  настоящих пауз). CI тесты не запускает.
- Версия `vpk` в `release.yml` и README совпадает с версией пакета `Velopack`. Обновляй их вместе.
- Карты (`RenderPipeline/Beatmapsets/`). Стадия `BeatmapsetsDownloader` только связывает два модуля:
  - `LocalBeatmapLibrary` — распакованные наборы в `danser/songs/{beatmapHash}.osz/`, по папке на запрошенный хэш.
    Карта считается локальной, если в её папке есть `.osu` с этим MD5. Установка атомарная: распаковка во временную
    папку, проверка хэша, перенос.
  - `BeatmapsetMirrors` — зеркала за `IBeatmapsetMirror` (Syui, Sayobot, Mino, osu!). Сначала id набора ищется по
    хэшу у зеркал по порядку (Sayobot искать не умеет и бросает `NotSupportedException`, поэтому его место в списке
    больше ни от чего не зависит), затем набор скачивается по этому id. Тело читается с контролем зависания и
    скорости (`BeatmapsetTransferLimits`), медленное зеркало на 30 минут уходит в конец очереди, а архив без
    нужной карты, битый или обрезанный отбрасывается, и пробуется следующее зеркало. `beatmap_not_found` уходит,
    только если хоть одно зеркало ответило «не знаю», а если все поиски упали, это `beatmapset_download_failed`.
  - Длину карты клиент больше не запрашивает: её только логировали, а неудачный запрос валил задачу даже с
    локальной картой.
- CI (`.github/workflows/release.yml`) ставит только .NET 9 SDK и в каждой платформе собирает два пакета: GUI
  (`scripts/publish-gui-release.ps1`, вывод в `release-assets/`) и CLI (`scripts/publish-cli-release.ps1`, вывод в
  `release-assets-cli/`). Скрипты удаляют свою папку вывода целиком, поэтому папки у них разные.
  Все проекты держи на `net9.0`, пока не обновлён `setup-dotnet` в workflow.
- Релиз запускается коммитом с subject `release: X.Y.Z`, запушенным в `avalonia`. По соглашению тот же коммит
  поднимает `<Version>`, `<InformationalVersion>` и `<ReleaseDate>` в `Version.props` (скрипты публикации
  переопределяют их через `-p:`, но локальные сборки репортят версию из `Version.props`).
  Такой коммит публикует GitHub Release для всех рендереров, поэтому делай его только по просьбе владельца.
- После выхода релиза нужно поднять `ClientRenderer:LatestVersion` в `SosuWeb.Render` (другой репозиторий) и
  пересобрать его образ. Только это заставляет работающие рендереры обновиться. Подробнее в `SosuWeb/AGENTS.md`.
- `ClientRenderer.GUI/publish-update-commands.txt` устарел, актуальны только скрипты в `scripts/`.
- `scripts/publish-linux-release.sh` — bash-версия обоих `.ps1` для Linux (без PowerShell): те же `packId`, каналы,
  папки вывода, имена `SHA256SUMS-linux*.txt` и проверка совпадения имён CLI с GUI. CI его не вызывает, поэтому
  меняя `.ps1` или `release.yml`, правь и его.

## Секреты

`settings/cookie.txt` (`osu_session`), `settings/osu-api.json` и `settings/renderer-settings.json` содержат секреты.
Не выводи их содержимое в ответы и не коммить. `ClientRenderer.CLI/renderer-settings.json` отслеживается git:
держи там только заглушки (в сборку он не попадает).
