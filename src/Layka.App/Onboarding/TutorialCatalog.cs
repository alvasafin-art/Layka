namespace Layka.App.Onboarding;

internal sealed record TutorialStep(string Russian, string English)
{
    public string Text => TutorialCatalog.T(Russian, English);
}

internal sealed record Tutorial(string Id, string Cover, int Seconds, string Russian, string English, TutorialStep[] Steps)
{
    public int Number => Array.IndexOf(TutorialCatalog.All, this) + 1;
    public string Title => TutorialCatalog.T(Russian, English);
    public int Progress(Settings settings) => Math.Clamp(settings.TutorialProgress.GetValueOrDefault(Id), 0, Steps.Length);
    public bool Ready => TutorialCatalog.Required(Id).All(file => File.Exists(TutorialCatalog.PathOf(file)));
}

internal static class TutorialCatalog
{
    internal static string T(string ru, string en) => Locale.Language == "ru" ? ru : en;
    internal static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "tutorial", name);
    internal static string[] Required(string id) => id switch
    {
        "05" => ["05-type.lk", "01-start.lk", "01-trim.png"],
        "02а" => ["02-vases.png", "02а-1.jpg", "02а-2.jpg"],
        "02б" or "02в" => ["02-studio.png", id + "-1.jpg"],
        "03" or "06" => ["03-meadow.lk"],
        "04" => ["04-twist.lk", "04-illustration.png"],
        "08" => ["08-van.png", "08-1.jpg", "expand-1.jpg"],
        "09" => ["09-chair.png", "09-weave.png", "09-1.jpg"],
        "10" => ["10-clean.lk", "10-1.jpg"],
        "07" => ["07-lamb.png", "07-cutout.png"],
        "11" => ["11-directional.lk"],
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    internal static readonly Tutorial[] All =
    [
        new("11", "11-directional.jpg", 50, "Направьте свет на портрете", "Relight a portrait",
        [
            new("Откройте «Фильтры» и добавьте свет в сцену.", "Open Filter and add a scene light."),
            new("Перетащите светящийся круг. Посмотрите, как свет скользит по лицу.", "Drag the circle. Watch the light move across the face."),
            new("Измените силу света ползунком.", "Adjust the light intensity."),
            new("Сравните с исходником и примените свет.", "Compare with the original and apply the light.")
        ]),
        new("04", "04-twist.jpg", 70, "Смарт-мокап на складках ткани", "Smart mockup on fabric",
        [
            new("В меню «Слой» выберите «Смарт-мокап…».", "Choose Smart Mockup from the Layer menu."),
            new("Увеличьте рисунок до 250–350 %. Козочка повторит изгибы ткани.", "Enlarge the print to 250–350%. Watch it follow the folds."),
            new("Измените затенение. Посмотрите на складку под рисунком.", "Adjust shading. Watch the fold under the print."),
            new("Измените текстуру поверхности и примените смарт-мокап.", "Adjust surface texture and apply the smart mockup.")
        ]),
        new("02в", "02в-1.jpg", 90, "Две правки за один запрос", "Two edits in one request",
        [
            new("Выберите инструмент «Области» для двух разных правок.", "Choose Regions to make two separate edits."),
            new("Обведите жёлтую кружку. Рядом появится поле запроса.", "Draw a box around the yellow mug. A prompt will appear beside it."),
            new("Теперь обведите лимон справа.", "Now draw a box around the lemon on the right."),
            new("Включите Pixel Perfect и выполните обе правки.", "Enable Pixel Perfect and run both edits."),
            new("Скройте рамки значком глаза. Кнопка корзины удаляет их.", "Hide the boxes with the eye icon. The bin deletes them."),
            new("Сравните варианты. Pixel Perfect сохраняет детали вокруг изменённых предметов.", "Compare the variants. Pixel Perfect preserves details outside the edits.")
        ]),
        new("03", "03-meadow.jpg", 100, "Фокус и туман по глубине", "Depth focus and mist",
        [
            new("Установите фокус на дальних горах.", "Focus on the distant mountains."),
            new("Перенесите фокус на мордочку барашка.", "Move focus to the lamb’s face."),
            new("Примените размытие, скройте его слой и откройте туман.", "Apply the blur, hide its layer and open fog."),
            new("Измените плотность тумана. Следите за горами.", "Change fog density. Watch the mountains."),
            new("Примените туман и сравните снимок с ним и без него.", "Apply fog and compare the photo with and without it.")
        ]),
        new("02а", "02-vases.png", 75, "Замените только одну вазу", "Replace just one vase",
        [
            new("Выделите центральную синюю вазу вместе с тенью.", "Select the centre blue vase and its shadow."),
            new("Откройте «Заполнить» для выделенной области.", "Open Fill for the selected area."),
            new("Откройте список вариантов стрелкой у кнопки заливки.", "Open the variant menu beside Fill."),
            new("Выберите два варианта заливки.", "Choose two variants."),
            new("Посмотрите второй вариант и сравните с исходником. Соседние вазы остались на месте.", "View the second variant and compare. The other vases stay in place.")
        ]),
        new("02б", "02-studio.png", 60, "Pixel Perfect без выделения", "Pixel Perfect without a selection",
        [
            new("Нажмите «Изменить». Для точечной правки достаточно описать предмет.", "Choose Edit. Identify the object in the prompt without making a selection."),
            new("Включите Pixel Perfect, чтобы сохранить окружение.", "Enable Pixel Perfect to preserve the surroundings."),
            new("Нажмите «Изменить», чтобы заменить кружку чайником.", "Click Edit to replace the mug with a teapot."),
            new("Сравните края лампы и фактуру стены при увеличении.", "Zoom in to compare the lamp edges and wall texture.")
        ]),
        new("05", "05-market.jpg", 155, "Автокомпоновка и библиотека", "Auto layout and the library",
        [
            new("Выберите на постере «FRUIT MARKET».", "Select «FRUIT MARKET» on the poster."),
            new("Создайте вертикальную автокомпоновку из двух строк.", "Create a vertical auto layout from both lines."),
            new("На панели слоёв перетащите «16 AUGUST» между «FRUIT MARKET» и «CITY GARDEN».", "In Layers, drag «16 AUGUST» between «FRUIT MARKET» and «CITY GARDEN»."),
            new("Добавьте вторую строку в подзаголовок и посмотрите, как сдвинутся дата и место.", "Add a line to the heading and watch the date and venue move."),
            new("Сохраните группу в ресурсы для второй афиши.", "Save the group to the library for a second poster."),
            new("На второй афише откройте «Ресурсы».", "Open Resources on the second poster."),
            new("Перетащите сохранённый блок под заголовок слева.", "Drag your saved block below the heading on the left."),
            new("Добавьте «Apple» из ресурсов на постер.", "Add the apple from Resources to the poster."),
            new("Потяните за угол рамки. Увеличьте яблоко чуть больше половины ширины постера.", "Drag a corner until the apple spans just over half the poster width."),
            new("Переместите яблоко в центр постера.", "Move the apple to the centre of the poster.")
        ]),
        new("08", "08-van.png", 90, "Уберите прохожего и расширьте кадр", "Remove a person and expand",
        [
            new("Выделите человека справа вместе с тенью.", "Select the person on the right with their shadow."),
            new("Удалите человека и сравните восстановленную траву.", "Remove the person and compare the restored grass."),
            new("Снимите выделение и выберите расширение до 16∶9.", "Deselect and set the expansion to 16∶9."),
            new("Нажмите «Применить» для генеративного расширения.", "Click Apply to generate the extended image.")
        ]),
        new("09", "09-1.jpg", 75, "Смените обивку по образцу", "Change the upholstery",
        [
            new("Откройте «Изменить» для фотографии кресла.", "Open Edit for the armchair photo."),
            new("Добавьте образец ткани и подтвердите выбор.", "Add the fabric reference and confirm."),
            new("Нажмите «Изменить» для замены обивки.", "Click Edit to replace the upholstery."),
            new("Удерживайте «Сравнить», чтобы проверить швы и ножки.", "Hold Compare to check the seams and legs."),
            new("Вернитесь к запросу и удалите образец крестиком.", "Return to the prompt and remove the reference.")
        ]),
        new("10", "10-plate.jpg", 55, "Впишите предмет в сцену", "Harmonize an object",
        [
            new("Выберите слой «Кружка» над фотографией стола.", "Select «Кружка» above the table."),
            new("На панели ИИ откройте «…» и выберите «Гармонизация».", "Choose More and Harmonize on the AI toolbar."),
            new("Скройте слой тени и посмотрите, как кружка отделится от стола.", "Hide the shadow layer and see how the mug lifts off the table.")
        ]),
        new("07", "07-lamb.png", 35, "Отделите барашка от фона", "Remove the background",
        [
            new("Выберите слой «Барашек».", "Select «Барашек»."),
            new("На панели ИИ откройте «…» и выберите «Удалить фон».", "Choose More and Remove background on the AI toolbar.")
        ]),
        new("06", "03-meadow.jpg", 50, "Верните цвет кистью по маске", "Restore colour with a mask",
        [
            new("Нажмите миниатюру маски на чёрно-белом слое.", "Click the mask thumbnail on the monochrome layer."),
            new("Проведите чёрной кистью по косынке.", "Brush the scarf in black to reveal its colour."),
            new("Поменяйте цвета местами клавишей X.", "Press X to swap foreground and background."),
            new("Белой кистью скройте часть синего мазка.", "Brush in white to hide part of the blue stroke.")
        ])
    ];
}
