using static Layka.App.Onboarding.TutorialCatalog;

namespace Layka.App.Onboarding;

// Stable names are persisted. A tip may be learned in a lesson or by performing the action.
internal sealed record Advice(string Id, string Title, string Text, string? Lesson = null, int Step = 0)
{
    internal static Advice Get(string id) => id switch
    {
        "tools" => new(id,T("Панель инструментов","Tools"),
            T("Здесь выбирают кисть, выделение, текст и другие инструменты. Варианты инструмента можно найти в меню его группы.","Choose a brush, selection, text or another tool here. Open a tool group for more options.")),
        "options" => new(id,T("Параметры инструмента","Tool options"),
            T("Эта строка меняется вместе с инструментом. Например, у кисти здесь настраивают размер и жёсткость.","This bar follows the current tool. For a brush, set its size and hardness here.")),
        "layers" => new(id,T("Слои","Layers"),
            T("Выберите слой для правки. Глаз скрывает его, а перетаскивание меняет порядок. Внизу можно добавить слой, маску или выполнить сведение.","Select a layer to edit it. Click the eye to hide it or drag to reorder. Use the buttons below to add a layer, add a mask or flatten the image.")),
        "properties" => new(id,T("Свойства","Properties"),
            T("Здесь можно точно настроить выбранный объект. Набор параметров зависит от типа слоя.","Fine-tune the selected object here. The controls depend on the type of layer.")),
        "history" => new(id,T("История","History"),
            T("Здесь записаны изменения документа. Нажмите на шаг, чтобы вернуться к нему. Пока вы не сделали новую правку, можно вернуться и к более позднему шагу.","Click a step to revisit an earlier state. You can move forward again until you make another edit.")),
        "ai-toggle" => new(id,T("Как открыть панель ИИ","Open the AI panel"),
            T("Нажмите эту кнопку, чтобы раскрыть инструменты ИИ. На пустом холсте можно создать изображение, на снимке — изменить его. В меню «…» есть дополнительные команды.","Click here to open AI tools. Create an image on an empty canvas or edit a photo. Open More (…) for extra actions.")),
        "create-panel" => new(id,T("Создание изображения","Create an image"),
            T("Опишите изображение, выберите модель внизу и нажмите кнопку запуска. Сверху можно добавить образец и открыть настройки.","Describe the image, choose a model below and click Run. Use the top row for references and settings.")),
        "edit-panel" => new(id,T("Редактирование изображения","Edit an image"),
            T("Укажите, что изменить. Сверху можно сменить операцию, добавить образец или отметить области. Внизу выберите модель и запустите правку.","Describe the change. Switch operations, add a reference or mark regions above. Choose a model and run the edit below.")),
        "advanced-panel" => new(id,T("Дополнительные настройки","Advanced settings"),
            T("Откройте параметры выбранной модели. Здесь можно проверить доступные размеры и другие настройки перед запуском.","Open the selected model’s options to review available sizes and other settings before running.")),
        "ai" => new(id, T("Инструменты ИИ","AI tools"),
            T("В меню «…» можно удалить фон, вписать объект в сцену и разложить изображение на слои.","Open More (…) to remove a background, harmonize an object or split an image into layers."),"07",2),
        "pixel" => new(id, "Pixel Perfect",
            T("Хотите заменить только один предмет? Включите Pixel Perfect, чтобы сохранить детали вокруг него. Предварительное выделение не обязательно.","Replacing just one object? Enable Pixel Perfect to preserve surrounding details. You can edit without making a selection."),"02б",2),
        "edit" => new(id,T("Правка без выделения","Edit without a selection"),
            T("Опишите предмет и его расположение. Например, «Замени жёлтую кружку слева на красный чайник».","Name the object and its location. For example, “Replace the yellow mug on the left with a red teapot.”"),"02б",1),
        "regions" => new(id,T("Несколько правок за один запрос","Multiple edits in one request"),
            T("Обведите каждый предмет рамкой и укажите, что изменить. Затем запустите все правки вместе.","Draw a box around each object, describe each change, then run all edits together."),"02в",2),
        "boxes" => new(id,T("Управление областями","Manage regions"),
            T("Рамки видны только с инструментом «Области». При смене инструмента ваши запросы сохраняются.","Boxes appear only while Regions is active. Switching tools keeps your prompts."),"02в",5),
        "fill" => new(id,T("Генеративная заливка","Generative fill"),
            T("При замене предмета выделите его с небольшим запасом и опишите, что должно появиться на его месте.","Leave a little space around the selected object and describe what should replace it."),"02а",2),
        "context" => new(id,T("Что видит модель?","What can the model see?"),
            T("Рамка контекста показывает часть снимка, которую увидит модель. Расширьте её, если для правки важно окружение.","The context frame shows what the model sees. Enlarge it when the surrounding scene matters.")),
        "remove" => new(id,T("Удаление кистью","Brush to remove"),
            T("Можно обойтись без выделения. Выберите «Удалить» и закрасьте объект вместе с его тенью.","Choose Remove and brush over the object and its shadow. No selection is needed."),"08",2),
        "expand" => new(id,T("Расширение кадра","Extend the frame"),
            T("Потяните за границы кадра или выберите пропорции. «Применить» запустит дорисовку.","Drag the frame edges or choose an aspect ratio. Apply starts generation."),"08",4),
        "sample" => new(id,T("Изображение-образец","Reference image"),
            T("Добавьте образец материала или стиля. В запросе уточните, что из него использовать.","Add a material or style reference. Describe what to use from it in your prompt."),"09",2),
        "compare" => new(id,T("Сравните с оригиналом","Compare with the original"),
            T("Удерживайте «Сравнить», чтобы увидеть исходник. Отпустите, чтобы вернуться к результату.","Hold Compare to see the original. Release to return to your result."),"08",2),
        "variants" => new(id,T("Варианты сохраняются","Your variants are saved"),
            T("Выбирайте результат по миниатюрам. Можно вернуться к любому варианту этой группы.","Select a thumbnail to switch results. You can revisit any variant in this group."),"02а",4),
        "harmonize" => new(id,T("Впишите предмет в сцену","Match an object to the scene"),
            T("Выберите слой с предметом над фоном. В меню «…» откройте «Гармонизация», чтобы согласовать освещение и тени.","Select the object layer above the background. Choose Harmonize under More (…) to match lighting and shadows."),"10",2),
        "light" => new(id,T("Свет на фотографии","Light your photo"),
            T("Перетащите источник по холсту. Следите за светом и тенями на рельефе объекта.","Drag the light across the canvas. Watch highlights and shadows follow the surface."),"11",2),
        "lights" => new(id,T("Смешивайте освещение","Mix lighting"),
            T("Добавьте второй источник и выберите для него другой цвет. Каждый источник настраивается отдельно.","Add a second light in another color. Each light has its own settings.")),
        "focus" => new(id,T("Выберите точку фокуса","Pick a focus point"),
            T("Включите выбор точки и нажмите на объект, который хотите оставить резким. Размытие учитывает расстояние до него.","Enable the focus picker and click the object to keep sharp. Blur follows scene depth."),"03",1),
        "fog" => new(id,T("Глубина фотографии","Depth in your photo"),
            T("Увеличьте плотность тумана. Дальние объекты скроются раньше, чем передний план.","Increase fog density. Distant objects fade before the foreground."),"03",4),
        "mockup" => new(id,T("Рисунок на поверхности","Design on a surface"),
            T("Увеличьте рисунок так, чтобы он пересёк складку. Смарт-мокап повторит изгиб ткани.","Enlarge the artwork across a fold. Smart Mockup follows the fabric’s contours."),"04",2),
        "texture" => new(id,T("Фактура материала","Surface texture"),
            T("Настройте затенение и текстуру поверхности, чтобы через рисунок проступили складки и детали материала.","Adjust shading and surface texture to reveal folds and material detail through the design."),"04",4),
        "mask" => new(id,T("Маска слоя","Layer mask"),
            T("Рисуйте на маске чёрным, чтобы скрыть часть слоя, и белым, чтобы вернуть её. Исходник сохранится.","Paint black on the mask to hide part of the layer and white to restore it. The original stays intact."),"06",2),
        "smart" => new(id,T("Смарт-объект","Smart object"),
            T("В смарт-объекте хранится исходник. Его можно масштабировать и редактировать отдельно.","A smart object keeps the original. You can scale it and edit its contents separately.")),
        "layout" => new(id,T("Попробуйте автокомпоновку","Try auto layout"),
            T("Объедините элементы в блок. Когда вы добавите строку текста, соседние элементы сдвинутся сами.","Group elements into a layout. Add a line of text and neighboring elements move automatically."),"05",2),
        "gap" => new(id,T("Настройте блок","Adjust your layout"),
            T("Здесь меняются направление и интервалы. Чтобы переставить элементы, поменяйте их порядок в слоях.","Adjust direction and gaps here. Reorder layers to move elements within the block."),"05",3),
        "library" => new(id,T("Своя библиотека","Your library"),
            T("Сохраняйте изображения и группы слоёв, чтобы использовать их в других документах.","Save images and layer groups to reuse them in other documents."),"05",5),
        "reuse" => new(id,T("Используйте повторно","Reuse your work"),
            T("Перетащите ресурс на холст другого документа. Слои блока можно редактировать.","Drag the resource onto another document. The block’s layers remain editable."),"05",6),
        "tabs" => new(id,T("Перенос между документами","Move between documents"),
            T("Скопируйте нужные слои, переключитесь на соседнюю вкладку и вставьте их в другой документ.","Copy the layers, switch tabs and paste them into another document.")),
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };
}

internal sealed class AdviceSession(Settings settings)
{
    private const int MaxTopics = 5;
    private static readonly long Pause = (long)TimeSpan.FromMinutes(2).TotalMilliseconds;
    private readonly HashSet<string> topics = [];

    // Related controls share a single opportunity while this editor is open.
    private static string Topic(string id) => id switch
    {
        "edit" or "pixel" or "sample" => "edit",
        "ai" or "remove" or "harmonize" => "ai",
        "fill" or "context" => "fill",
        "regions" or "boxes" => "regions",
        "compare" or "variants" => "variants",
        "light" or "lights" => "light",
        "mockup" or "texture" => "mockup",
        "layout" or "gap" => "layout",
        "library" or "reuse" => "library",
        _ => id
    };
    private long active, lastInput;
    internal void Input(long now)
    {
        if (lastInput > 0) active += Math.Clamp(now - lastInput, 0, 30000);
        lastInput = now;
    }
    internal bool CanSuggest => settings.ShowToolTipsOnFirstUse &&
        topics.Count < MaxTopics && (topics.Count == 0 || active >= Pause);
    internal static bool IsGuide(string id) => id is "tools" or "options" or "layers" or "properties" or "history" or "ai-toggle"
        or "ai" or "create-panel" or "edit-panel" or "advanced-panel";
    internal bool CanOffer(Advice tip) => IsGuide(tip.Id) ? settings.ShowToolTipsOnFirstUse && !Learned(tip) : CanSuggest && !topics.Contains(Topic(tip.Id)) && !Learned(tip);
    internal bool Learned(Advice tip) => settings.LearnedTips.Contains(tip.Id) ||
        tip.Lesson != null && settings.TutorialProgress.GetValueOrDefault(tip.Lesson) >= tip.Step ||
        tip.Id == "pixel" && settings.TutorialProgress.GetValueOrDefault("02в") >= 4;
    internal void Learn(string id)
    {
        if (settings.ShowToolTipsOnFirstUse && settings.LearnedTips.Add(id)) settings.Save();
    }
    internal void Shown(Advice tip)
    {
        if (IsGuide(tip.Id)) { Learn(tip.Id); return; }
        topics.Add(Topic(tip.Id));
        active = 0;
        Learn(tip.Id);
    }
}
