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

    public static IReadOnlyList<MotionHeroDefinition> Heroes { get; } = Array.AsReadOnly(new[] { HM, TR });
}
