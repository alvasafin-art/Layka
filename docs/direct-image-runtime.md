# Direct API в Layka

## BetterToken и Nano Banana 3

1. В «ИИ → Подключения» используйте адрес `https://bettertoken.ai/v1` и формат «Авто» или OpenAI Images. Укажите ключ BetterToken в карточке подключения. Каталог провайдера доступен по `GET /v1/models`. При ручном выборе введите модель `nano-banana-3` ровно в таком виде.
2. Назначьте эту модель операциям «Создать», «Изменить» и «Заполнить». Для маски сначала выделите область на холсте и запустите «Заполнить». Layka использует отдельный PNG маски для нативного запроса и возвращает результат в слой с исходной маской выделения. Проверьте край и примените Undo.
3. Для выделения объекта по прозрачности, декомпозиции и SVG назначьте ту же модель соответствующим операциям. Маска и SVG используют 1K или 2K. Декомпозиция запрашивает до шести выходов. BetterToken считает каждый фактически возвращённый слой. Прямой апскейл и 8K у этой модели на BetterToken недоступны. Для апскейла выберите отдельную модель, которая явно поддерживает эту операцию.

В стандартном профиле обычная правка может идти через OpenAI Images, а для нативной маски Layka заранее выбирает Gemini. Для принудительного выбора Gemini выберите **BetterToken**, откройте «Дополнительно» и в формате API выберите Gemini. Один профиль обслуживает оба формата. Для подключения BetterToken на стандартном адресе продолжит использоваться ранее сохранённый ключ. Если запись каталога исключает Gemini или запрос отклонён, Layka не отправляет его через OpenAI Images. Расширенные возможности BetterToken и расчёт стоимости описаны в [обновлении Nano Banana](https://docs.bettertoken.ai/en/model-updates/nano-banana), [справке генерации Gemini](https://docs.bettertoken.ai/en/api-reference/gemini-images-generations), [справке редактирования Gemini](https://docs.bettertoken.ai/en/api-reference/gemini-images-edits) и [справке OpenAI Images](https://docs.bettertoken.ai/en/api-reference/nano-banana). [Справка каталога и SDK](https://docs.bettertoken.ai/en/guides/sdk-examples#list-available-models).

[Список провайдеров, RU Graphite](direct-image-runtime/api-runtime-bettertoken-ru-providers.png) · [Выбранный Gemini, RU Graphite](direct-image-runtime/api-runtime-bettertoken-ru-selected.png) · [Выбранный Gemini, узкое окно EN Light Neutral](direct-image-runtime/api-runtime-bettertoken-en-selected.png).

## Матрица исполнения

«Правка» требует изображения на входе и выходе. «Маска» означает предусмотренный контрактом параметр. «Реф.» означает маску как отдельный референс с локальным ограничением по исходному выделению. Изменение фона, согласование, сценовое и световое редактирование выполняются Layka как операции редактирования. Согласование только по тону и цвету обрабатывается редактором локально.

| AiTaskKind | OpenAI Images / совместимый API | Gemini generateContent | Google Interactions NB3 | OpenRouter Images | Polza | Чат с изображениями |
| --- | --- | --- | --- | --- | --- | --- |
| GenerateImage | Да | Да | Да | Да | Да | Да |
| ImageEdit | Правка | Правка | Правка | Правка | Правка | Правка |
| GenerativeFill | Маска или реф. | Маска NB3 / реф. | Маска | Реф. | Реф. | Реф. |
| RemoveObject | Маска или реф. | Маска NB3 / реф. | Маска | Реф. | Реф. | Реф. |
| GenerativeExpand | Маска или реф. | Маска NB3 / реф. | Маска | Реф. | Реф. | Реф. |
| ChangeBackground | Правка | Правка | Правка | Правка | Правка | Правка |
| Harmonize | Правка | Правка | Правка | Правка | Правка | Правка |
| MatchToScene | Правка | Правка | Правка | Правка | Правка | Правка |
| Relight | Правка | Правка | Правка | Правка | Правка | Правка |
| Upscale | При объявленном `upscale_factor` | — | `image_config.task` и размер выхода | — | Topaz или объявленный апскейлер | — |
| SelectSubject | RGBA или объявленная отдельная маска | NB3 BetterToken или заявленная прозрачность | RGBA | При объявленном прозрачном фоне | При объявленном прозрачном фоне | — |
| ObjectSelection | RGBA или объявленная отдельная маска | NB3 BetterToken или заявленная прозрачность | RGBA | При объявленном прозрачном фоне | При объявленном прозрачном фоне | — |
| DecomposeImage | Заявленный стек слоёв | NB3 BetterToken или заявленные слои | Да | — | — | — |
| GenerateSvg | Заявленная поддержка SVG | NB3 BetterToken или заявленный SVG | Да | — | — | — |

Для совместимого с Images API сервера каталог модели может объявить `"svg_protocols": ["images"]` или предложить `svg` среди значений `output_format`. Если формат доступен, Layka явно запрашивает `output_format=svg`. Поддерживается ответ `image/svg+xml` или один элемент `data` с полем `svg`, `b64_json` или `url`. Для декомпозиции укажите `"layers_protocols": ["images"]` и поддержку редактирования. Массив `data` должен содержать от 2 до 32 изображений одного размера, начиная с фона. Передние планы должны содержать видимые пиксели и прозрачность. Обычные варианты генерации остаются вариантами.

В ComfyUI можно назначить собственный workflow этим же операциям. Для SVG привяжите промпт и сохраните один файл SVG. Для декомпозиции привяжите исходное изображение и возвращайте слои одним пакетом от фона к переднему плану. При наличии итоговых файлов временные превью игнорируются. Для пакетов движков с несколькими выходными узлами порядок задаёт `outputNodes`.

У модели, которая принимает только текст, доступны операции без входных изображений. Чат принимает `message.images` у OpenRouter и совместимых моделей, а у BetterToken — также изображение из `message.content`. Размер и пропорции идут в `google.image_config` у BetterToken, а в `image_config` у OpenRouter. Неизвестный совместимый чат отклоняет явный размер и качество, если у его адаптера нет соответствующего поля. Результат референсной правки зависит от следования промпту. Локальная маска защищает пиксели вне области, даже если ответ изменил весь кадр. Мягкость выделения сохраняется в документе отдельно от бинарной маски Gemini. Фоновое выделение использует видимый передний план, прозрачный фон и исходные пиксели документа. Однородный альфа-канал, в том числе полупрозрачный, отклоняется. Отдельная маска требует объявленного контракта, размеров исходника и различимых областей в непрозрачной градации серого. В совместимой схеме для стенда `mask_output=white_foreground|black_foreground` задаёт полярность `data[].mask`. В [fal BiRefNet V2](https://fal.ai/models/fal-ai/birefnet/v2/api) с `mask_only: true` маска приходит в `image.url`. Окрашенное изображение отклоняется.

Для OpenAI один вход отправляется как `image`, несколько как `image[]`. Если у шлюза объявлен `image[]`, массив используется и для одного входа. `output_format` отправляется при объявленном параметре и поддержке контракта. Для Gemini содержимое запроса идёт в порядке «текст, исходник, маска, дополнительные референсы». Google Interactions сохраняет свою схему и заголовок ревизии. Для нативных масок список 1K/2K показан в редакторе. Явные 4K и 8K останавливают запуск до HTTP. Подтверждённые параметры каталога передаются только в разрешённом для транспорта и операции контейнере. Булево `false` как значение параметра сериализуется, а запрет поля проверяется отдельно. Если transport или операция не принимают сохранённое значение, Layka сообщает, какое поле следует изменить.

Справки [OpenAI Image Edits](https://developers.openai.com/api/reference/resources/images/methods/edit), [Gemini Image Generation](https://ai.google.dev/gemini-api/docs/image-generation), [OpenRouter Images и референсы](https://openrouter.ai/blog/tutorials/image-generation/), [мультимодальные ответы OpenRouter](https://openrouter.ai/docs/guides/overview/multimodal/image-generation), [Polza Image Generation](https://polza.ai/collections/image) и [Polza Media API](https://github.com/polza-ai/docs/tree/main/api-reference/media).

## Проверка без ключа и списаний

Запустите из корня Layka через SDK .NET 10.

```powershell
dotnet test Layka.slnx -m:1 --filter 'FullyQualifiedName~DirectImageEditTests|FullyQualifiedName~ImageConnectionTests|FullyQualifiedName~GeminiImageTests'
```

- `DirectImageEditTests` проверяет отправленный multipart, JSON с бинарной маской, поллинг Polza, холст и Undo. Один и тот же тест с асимметричной маской проходит для BetterToken и для другого домена с путём и ID `workshop/ink-v5`. Сервер возвращает одноцветный кадр целиком. Проверяются RGB8 и RGB16, край, пиксели вне выделения, закрытие вкладки из очереди и изоляция ошибки.
- `ImageConnectionTests` проверяет BetterToken на обезличенных ответах каталога, Images и чата. Стенд с другим ID загружает метаданные через настоящий локальный HTTP GET по адресу с префиксом и проверяет выбор Gemini для маски и прозрачности. Отдельные сценарии проверяют ноль POST для запретов и явно несовместимых параметров, типы и вложенность полей, RGBA, обе полярности отдельной маски, выход fal, границы адресов, различие отмены и таймаута и безопасные ошибки 400, 401, 403, 404, 422, 429 и 503.
- `GeminiImageTests` проверяет существующий Google Interactions, обнаружение и пути на шлюзе. OpenRouter Images проверен на формировании JSON. Polza проверена с локальной заглушкой, выполняющей POST, статусный GET и отдельную выдачу PNG.

### Снимки тестового холста

| Сценарий | Graphite | Light Neutral |
| --- | --- | --- |
| Асимметричная мягкая маска | [До, RU · RGB8](direct-image-runtime/api-runtime-ru-Classic-before.png) · [После](direct-image-runtime/api-runtime-ru-Classic-after.png) | [До, EN · RGB16](direct-image-runtime/api-runtime-en-LightNeutral-before.png) · [После](direct-image-runtime/api-runtime-en-LightNeutral-after.png) |
| Нижняя панель ИИ | [Авто, RU](direct-image-runtime/api-runtime-ru-Classic-toolbar.png) · [Предупреждение при 4K](direct-image-runtime/api-runtime-ru-Classic-blocked.png) | [Авто, EN](direct-image-runtime/api-runtime-en-LightNeutral-toolbar.png) · [Предупреждение при 4K](direct-image-runtime/api-runtime-en-LightNeutral-blocked.png) |
| Очередь / ошибка | [Очередь, EN](direct-image-runtime/api-runtime-en-Classic-queue.png) · [HTTP 402](direct-image-runtime/api-runtime-en-Classic-error.png) | [Очередь, RU](direct-image-runtime/api-runtime-ru-LightNeutral-queue.png) · [HTTP 402](direct-image-runtime/api-runtime-ru-LightNeutral-error.png) |

При несовместимом разрешении для нативной маски Layka показывает предупреждение над холстом и блокирует запуск до отправки запроса. В параметрах генерации выберите «Авто», 1K или 2K. При совместимых настройках панель сохраняет обычную высоту.

### Обезличенные примеры запросов

```http
GET /v1/models
Authorization: Bearer <fixture>
```

```http
POST /v1beta/models/nano-banana-3:generateContent
x-goog-api-key: <fixture>
X-BetterToken-Max-Images: 1
Content-Type: application/json
```

```json
{
  "contents": [{"role":"user","parts":[
    {"text":"Recolor the selected area."},
    {"inlineData":{"mimeType":"image/png","data":"<source>"},"imageMetadata":{"referenceType":"BASE_IMAGE"}},
    {"inlineData":{"mimeType":"image/png","data":"<mask>"},"imageMetadata":{"referenceType":"MASK"}},
    {"inlineData":{"mimeType":"image/png","data":"<reference>"}}
  ]}],
  "generationConfig":{
    "responseModalities":["IMAGE"],
    "imageConfig":{"aspectRatio":"1:1","imageSize":"1K"}
  }
}
```

```http
POST /v1/images/edits
Authorization: Bearer <fixture>
Content-Type: multipart/form-data; boundary=<boundary>
```

Поля формы обычной правки BetterToken включают `model=nano-banana-3`, `prompt`, `image_size`, `aspect_ratio`, `response_format=b64_json`, `image=image-1.png`.

## Проверка после объединения с api-setup

- Обновите каталог BetterToken и убедитесь, что запись сохранила буквальный ID и `supported_endpoint_types` в `AdvertisedParameters`. При отсутствии поля работают декларативные параметры BetterToken. Тесту каталога подайте тот же список на другом хосте с префиксом и изменённым ID.
- Выберите BetterToken для заполнения и другое подключение для генерации. В двух заглушках проверьте адрес, ключ каждого профиля, точный ID, вариант протокола и один POST на вариант. Перезапустите приложение и повторите на сохранённых назначениях. `supported_endpoint_types` остаётся метаданными каталога.
- При совместной проверке используйте опубликованные SHA #3 и #4. Ключ, назначение модели и каталог связаны с исходным профилем. Смена маршрута внутри профиля сохраняет его `CredentialEndpoint`. Выбор модели для операции проверяется по тому же контракту, что и запуск. Совместную сборку и проверку сохранения профилей ведёт PR #3.

## Сверка аудита

| Пункт | Причина в версии 1.0.2 | Проверка изменения |
| --- | --- | --- |
| 1.2 | Загрузка только с origin API и нескольких доменов Polza | URL из ответа открывается без учётных данных. Редиректы отключены. Публичный IP проверяется на подключении. Локальная заглушка Polza проверяет запросы с ключом и загрузку без ключа. |
| 1.3 | Прямой Gemini принимал единственный ID и формат Interactions | Выбор модели и транспорта разделён. Есть тесты внешнего пути, буквального ID, двух транспортов одной модели и NB3 на BetterToken. |
| 1.4 | Ошибка HTTP без пригодной причины, сырой текст ошибки Gemini | Ограниченный JSON классифицируется по коду и содержимому. Тесты проверяют статус, причину и отсутствие посторонних данных. |
| 1.5 | Всегда `image[]` и значение `output_format` без объявления | Контракты multipart проверяются на отправленных данных. Бинарный PNG маски имеет те же размеры, что и первый файл. |
| 1.6 | HTTP без срока и поллинг без конца при прямом вызове | Общий срок до шести минут на запрос и его результат. Загрузка, ожидание статуса и тело ошибки используют один токен. Тест зависания использует сокращённый срок. |
| 1.7 | Апскейл через обычную правку, cutout без прозрачности | Апскейл требует явной возможности. Для совместимого API проверяются множитель и размер, для RGBA — наличие прозрачной и видимой области. |
| 3.9 | Глобальный статус блокировал запуск в другом документе | У каждого документа есть состояние и отмена, а очередь сохраняет одно окно исполнения. Закрытие и устаревшие входы отменяют применение. |

Контрактные проверки используют синтетические изображения, управляемые HTTP-ответы и отдельный профиль. В отдельной проверке реального BetterToken компоненты Layka получили каталог, создали изображение, изменили его по референсу через Images и Gemini и заполнили область по бинарной маске. Для всех четырёх запросов получены изображения 1024×1024 и сведения о списании. Полный пользовательский сценарий на реальном аккаунте, остальные разрешения и внешний CDN эта проверка не охватывает.
