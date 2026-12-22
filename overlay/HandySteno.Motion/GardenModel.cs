namespace HandySteno.Motion;

public sealed record MotionTransition(string Id, string From, string To, string Cause, string Event, string? Timing);

public sealed record MotionHeroDefinition(string Code, IReadOnlyList<string> States, IReadOnlyList<MotionTransition> Transitions);

public static class GardenModel
{
    public static MotionHeroDefinition HM { get; } = new("HM",
        Array.AsReadOnly(new[] { "дома", "дома.ждёт", "складывается", "летит", "превращается.раздвоение", "работает", "возвращается.полив", "превращается.слияние", "работает.трос", "возвращается", "разворачивается", "итог" }),
        Array.AsReadOnly(new MotionTransition[]
        {
            new("HM-1", "дома", "дома.ждёт", "W", "*.queued", "fold"),
            new("HM-2", "дома", "складывается", "W", "loudness.working", "fold"),
            new("HM-3", "дома.ждёт", "летит", "W", "loudness.working", "flight"),
            new("HM-4", "складывается", "летит", "H", "fold done", "flight"),
            new("HM-5", "летит", "превращается.раздвоение", "H", "landed", "split"),
            new("HM-6", "превращается.раздвоение", "работает", "H", "split done", "build"),
            new("HM-7", "работает", "возвращается.полив", "W", "loudness.done + speakers.done", "return_travel"),
            new("HM-8", "возвращается.полив", "превращается.слияние", "H", "at start", "melt"),
            new("HM-9", "превращается.слияние", "работает.трос", "H", "merged", "handle"),
            new("HM-10", "работает.трос", "возвращается", "H", "pulled", "flight"),
            new("HM-11", "работает", "возвращается", "W", "no_speech", "flight"),
            new("HM-12", "работает", "дома.ждёт", "W", "*.skipped busy", "flight"),
            new("HM-13", "возвращается", "разворачивается", "H", "home reached", "fold"),
            new("HM-14", "разворачивается", "итог", "H", "unfold done", "shake"),
            new("HM-15", "итог", "складывается", "U", "галочка «Собеседники»", "fold"),
            new("HM-16", "итог", "складывается", "U", "«Разобрать, кто говорит» / кнопка «Кто говорит»", "fold"),
            new("HM-17", "работает", "возвращается", "H", "проехал всю шкалу", "flight"),
        }));

    public static MotionHeroDefinition TR { get; } = new("TR",
        Array.AsReadOnly(new[] { "нет", "в очереди", "работает.пашет", "ждёт.данных", "работает.смотрит", "работает.курит", "ждёт.звонка", "в конце", "итог" }),
        Array.AsReadOnly(new MotionTransition[]
        {
            new("TR-1", "нет", "в очереди", "W", "loudness.queued", null),
            new("TR-2", "в очереди", "в очереди", "W", "loudness.queued", null),
            new("TR-3", "нет", "работает.пашет", "H", "HM: ромашка долетела из дома до начала шкалы", "tr_build"),
            new("TR-4", "в очереди", "работает.пашет", "H", "HM: ромашка долетела из дома до начала шкалы", "tr_build"),
            new("TR-5", "работает.пашет", "ждёт.данных", "W", "loudness.add", null),
            new("TR-6", "ждёт.данных", "работает.пашет", "W", "loudness.add", null),
            new("TR-7", "работает.пашет", "работает.смотрит", "T", "тишина под плугом ≥ silence_look", "driver_lean"),
            new("TR-8", "работает.смотрит", "работает.пашет", "T", "под плугом снова звук", "driver_back"),
            new("TR-9", "работает.смотрит", "работает.курит", "T", "тишина под плугом ≥ silence_smoke", "smoke_in"),
            new("TR-10", "работает.курит", "работает.пашет", "T", "под плугом снова звук", "extinguish"),
            new("TR-11", "работает.*", "ждёт.звонка", "W", "loudness.skipped busy", "lift"),
            new("TR-12", "ждёт.звонка", "работает.пашет", "W", "loudness.working, queue = 0", "lift"),
            new("TR-13", "работает.пашет", "в конце", "W", "loudness.done", "lift"),
            new("TR-14", "работает.*", "в конце", "W", "loudness.done + no_speech silence", "shrug"),
            new("TR-15", "в конце", "итог", "H", "за трактором нет работы", "melt"),
            new("TR-16", "работает.*", "итог", "W", "loudness.failed", "failed_fade"),
            new("TR-17", "нет", "итог", "W", "loudness.skipped offline", null),
            new("TR-18", "нет", "итог", "W", "loudness.skipped missing", null),
            new("TR-19", "в очереди", "итог", "W", "loudness.skipped offline|missing", null),
            new("TR-20", "нет", "итог", "S", "открыта готовая запись", null),
            new("TR-21", "работает.*", "итог", "S", "анимация выключена (настройка или Windows)", null),
        }));

    public static MotionHeroDefinition GD { get; } = new("GD",
        Array.AsReadOnly(new[] { "дома", "складывается", "летит", "превращается", "работает.идёт", "работает.думает", "работает.сажает", "ждёт", "работает.пересаживает", "работает.меняет", "возвращается", "улетает", "раскрывается", "итог" }),
        Array.AsReadOnly(new MotionTransition[]
        {
            new("GD-1", "дома", "превращается", "H", "TR раздвоение", "gardener_morph"),
            new("GD-2", "дома", "складывается", "W", "speakers.working", "fold"),
            new("GD-3", "превращается", "работает.идёт", "H", "превращение закончено", "gardener_morph"),
            new("GD-4", "летит", "превращается", "H", "прилетел", "gardener_morph"),
            new("GD-5", "работает.идёт", "работает.сажает", "W", "speakers.add", "plant"),
            new("GD-6", "работает.сажает", "работает.идёт", "H", "посадил", "emotion"),
            new("GD-7", "работает.идёт", "работает.думает", "W", "speakers.add пусто", "settle"),
            new("GD-8", "работает.думает", "работает.идёт", "W", "speakers.add", "settle"),
            new("GD-9", "работает.идёт", "ждёт", "H", "впереди тот, кто перед ним", "settle"),
            new("GD-10", "ждёт", "работает.идёт", "H", "впереди ушли дальше", "settle"),
            new("GD-11", "работает.идёт", "ждёт", "W", "speakers.skipped busy", null),
            new("GD-12", "ждёт", "работает.идёт", "W", "speakers.working", null),
            new("GD-13", "работает.идёт", "работает.пересаживает", "W", "speakers.done+revise", "replant_think"),
            new("GD-14", "работает.идёт", "возвращается", "W", "speakers.done+revise", "board"),
            new("GD-15", "работает.пересаживает", "возвращается", "H", "обошёл все", "board"),
            new("GD-16", "работает.идёт", "возвращается", "W", "speakers.skipped", "board"),
            new("GD-17", "работает.идёт", "итог", "W", "speakers.failed", "fade"),
            new("GD-18", "возвращается", "дома", "H", "доехал или долетел", "return_travel"),
            new("GD-19", "итог", "работает.меняет", "U", "меню знака → собеседник", "edit_scene"),
            new("GD-20", "работает.меняет", "итог", "H", "посадил", "edit_scene"),
            new("GD-21", "дома", "итог", "S", "анимация выключена", null),
            new("GD-22", "складывается", "летит", "H", "fold done", "flight"),
            new("GD-23", "возвращается", "улетает", "H", "снова ромашка", "flight"),
            new("GD-24", "улетает", "раскрывается", "H", "home reached", "fold"),
            new("GD-25", "раскрывается", "итог", "H", "unfold done", null),
        }));

    public static MotionHeroDefinition ZN { get; } = new("ZN",
        Array.AsReadOnly(new[] { "нет", "растёт", "стоит.у_борозды", "растёт.до_ленты", "стоит.на_ленте", "уходит", "скрыт", "итог.серый", "итог" }),
        Array.AsReadOnly(new MotionTransition[]
        {
            new("ZN-1", "нет", "растёт", "H", "GD-5", "plant"),
            new("ZN-2", "растёт", "стоит.у_борозды", "H", "вырос", "plant"),
            new("ZN-3", "стоит.у_борозды", "растёт.до_ленты", "H", "полили", "grow"),
            new("ZN-4", "растёт.до_ленты", "стоит.на_ленте", "H", "вырос", "grow"),
            new("ZN-5", "стоит.на_ленте", "уходит", "H", "GD пересаживает или меняет", "sign_cut"),
            new("ZN-6", "уходит", "растёт", "H", "посадил новый", "sign_grow"),
            new("ZN-7", "стоит.на_ленте", "итог", "W", "speakers.done+revise", null),
            new("ZN-8", "итог", "скрыт", "U", "галочка «Собеседники» снята", "sweep"),
            new("ZN-9", "скрыт", "итог", "U", "галочка «Собеседники» поставлена", "sweep"),
            new("ZN-10", "нет", "итог.серый", "W", "speakers.failed", "fade"),
            new("ZN-11", "итог", "итог", "U", "указатель у шкалы", "breeze"),
            new("ZN-12", "итог", "итог", "U", "запись играет", "breeze"),
        }));

    public static IReadOnlyList<MotionHeroDefinition> Heroes { get; } = Array.AsReadOnly(new[] { HM, TR, GD, ZN });
}
