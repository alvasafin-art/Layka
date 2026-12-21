# Direct API в Layka

## BetterToken и Nano Banana 3

1. В «ИИ → Подключения» используйте адрес `https://bettertoken.ai/v1` и формат «Авто» или OpenAI Images. Укажите ключ BetterToken в карточке подключения. Каталог провайдера доступен по `GET /v1/models`. При ручном выборе введите модель `nano-banana-3` ровно в таком виде.
2. Назначьте эту модель операциям «Создать», «Изменить» и «Заполнить». Для маски сначала выделите область на холсте и запустите «Заполнить». Layka использует отдельный PNG маски для нативного запроса и возвращает результат в слой с исходной маской выделения. Проверьте край и примените Undo.
3. Для выделения объекта по прозрачности, декомпозиции и SVG назначьте ту же модель соответствующим операциям. Маска и SVG используют 1K или 2K. Декомпозиция запрашивает до шести выходов. BetterToken считает каждый фактически возвращённый слой. Прямой апскейл и 8K у этой модели на BetterToken недоступны. Для апскейла выберите отдельную модель, которая явно поддерживает эту операцию.

Обычное редактирование может идти через OpenAI Images, если оно доступно в выбранном профиле. При нативной маске Layka выбирает Gemini до отправки. Расширенные возможности BetterToken и расчёт стоимости описаны в [обновлении Nano Banana](https://docs.bettertoken.ai/en/model-updates/nano-banana), [справке генерации Gemini](https://docs.bettertoken.ai/en/api-reference/gemini-images-generations), [справке редактирования Gemini](https://docs.bettertoken.ai/en/api-reference/gemini-images-edits) и [справке OpenAI Images](https://docs.bettertoken.ai/en/api-reference/nano-banana). [Справка каталога и SDK](https://docs.bettertoken.ai/en/guides/sdk-examples#list-available-models).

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
| SelectSubject | При поддержке RGBA | NB3 BetterToken или заявленная прозрачность | RGBA | При объявленном прозрачном фоне | При объявленном прозрачном фоне | — |
| ObjectSelection | При поддержке RGBA | NB3 BetterToken или заявленная прозрачность | RGBA | При объявленном прозрачном фоне | При объявленном прозрачном фоне | — |
| DecomposeImage | — | NB3 BetterToken или заявленные слои | Да | — | — | — |
| GenerateSvg | — | NB3 BetterToken или заявленный SVG | Да | — | — | — |

У модели, которая принимает только текст, доступны операции без входных изображений. Явно заданный чат требует модели, которая отдаёт `message.images`. Результат референсной правки зависит от следования промпту. Локальная маска защищает пиксели вне области, даже если ответ изменил весь кадр. Мягкость выделения сохраняется в документе отдельно от бинарной маски Gemini. Фоновое выделение использует альфа-канал ответа и исходные пиксели документа. Непрозрачный серый кадр модели общего назначения отклоняется.

Для OpenAI один вход отправляется как `image`, несколько как `image[]`. Если у шлюза объявлен `image[]`, массив используется и для одного входа. `output_format` отправляется при объявленном параметре и поддержке контракта. Для Gemini содержимое запроса идёт в порядке «текст, исходник, маска, дополнительные референсы». Google Interactions сохраняет свою схему и заголовок ревизии.

Справки [OpenAI Image Edits](https://developers.openai.com/api/reference/resources/images/methods/edit), [Gemini Image Generation](https://ai.google.dev/gemini-api/docs/image-generation), [OpenRouter Images и референсы](https://openrouter.ai/blog/tutorials/image-generation/), [мультимодальные ответы OpenRouter](https://openrouter.ai/docs/guides/overview/multimodal/image-generation), [Polza Image Generation](https://polza.ai/collections/image) и [Polza Media API](https://github.com/polza-ai/docs/tree/main/api-reference/media).

## Проверка без ключа и списаний

Запустите из корня Layka через SDK .NET 10.

```powershell
dotnet test Layka.slnx -m:1 --filter 'FullyQualifiedName~DirectImageEditTests|FullyQualifiedName~ImageConnectionTests|FullyQualifiedName~GeminiImageTests'
```

- `DirectImageEditTests` проверяет отправленный multipart, JSON с бинарной маской, поллинг Polza, холст и Undo. Один и тот же тест с асимметричной маской проходит для BetterToken и для другого домена с путём и ID `workshop/ink-v5`. Сервер возвращает одноцветный кадр целиком. Проверяются RGB8 и RGB16, край, пиксели вне выделения, закрытие вкладки из очереди и изоляция ошибки.
- `ImageConnectionTests` проверяет выбор OpenAI Images и Gemini на BetterToken, мультимодальный чат, апскейлер с заявленным множителем, cutout, границы адресов, отмену зависшего транспорта и безопасные сообщения 400, 401, 403, 404, 422, 429 и 503.
- `GeminiImageTests` проверяет существующий Google Interactions, обнаружение и пути на шлюзе. OpenRouter Images проверен на формировании JSON. Polza проверена с локальной заглушкой, выполняющей POST, статусный GET и отдельную выдачу PNG.

### Снимки тестового холста

| Сценарий | Graphite | Light Neutral |
| --- | --- | --- |
| Асимметричная мягкая маска | [До, RU · RGB8](direct-image-runtime/api-runtime-ru-Classic-before.png) · [После](direct-image-runtime/api-runtime-ru-Classic-after.png) | [До, EN · RGB16](direct-image-runtime/api-runtime-en-LightNeutral-before.png) · [После](direct-image-runtime/api-runtime-en-LightNeutral-after.png) |
| Очередь / ошибка | [Очередь, EN](direct-image-runtime/api-runtime-en-Classic-queue.png) · [HTTP 402](direct-image-runtime/api-runtime-en-Classic-error.png) | [Очередь, RU](direct-image-runtime/api-runtime-ru-LightNeutral-queue.png) · [HTTP 402](direct-image-runtime/api-runtime-ru-LightNeutral-error.png) |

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
- При ручном разрешении пересечений сохраните построение профиля, чтение каталога и `ConnectionKey` из api-setup. В runtime оставьте `DirectImageProtocols.Resolve`, применение результата и сетевой транспорт. Передавайте один и тот же `CredentialEndpoint` в чтение ключа профиля, независимо от URL исполнения. В `ImageOperationModels` проверяйте `Contract(task)` для каждого кандидата, включая слой, SVG и утилиты.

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

Контрактные проверки используют синтетические изображения, управляемые HTTP-ответы и отдельный профиль. Реальные платные вызовы и поведение внешних CDN в сети не проверялись.
