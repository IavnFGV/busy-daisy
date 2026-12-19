(() => {
  const TAU = 2 * Math.PI;
  // The box is two units wide. A round cap adds half the stroke width at each end.
  const strokeWidth = 0.072;
  const gap = 0.006;

  const dash = (x1, y1, x2, y2) => ({
    x: (x1 + x2) / 2,
    y: (y1 + y2) / 2,
    a: Math.atan2(x2 - x1, y1 - y2),
    h: Math.max(0.003, (Math.hypot(x2 - x1, y2 - y1) - strokeWidth - gap) / 2),
  });

  const line = ([x1, y1], [x2, y2], count) =>
    Array.from({ length: count }, (_, i) => {
      const t0 = i / count;
      const t1 = (i + 1) / count;
      return dash(
        x1 + (x2 - x1) * t0, y1 + (y2 - y1) * t0,
        x1 + (x2 - x1) * t1, y1 + (y2 - y1) * t1
      );
    });

  const path = (points, counts) => counts.flatMap((count, i) =>
    line(points[i], points[i + 1], count));

  const rectangle = (left, top, right, bottom, horizontal, vertical) => path(
    [[left, top], [right, top], [right, bottom], [left, bottom], [left, top]],
    [horizontal, vertical, horizontal, vertical]
  );

  // Sample a curve by distance so the strokes are evenly spaced on ellipses too.
  const curve = (point, count) => {
    const samples = 256;
    const points = Array.from({ length: samples + 1 }, (_, i) => point(i / samples));
    const lengths = [0];
    for (let i = 1; i <= samples; i++) {
      lengths.push(lengths[i - 1] + Math.hypot(
        points[i][0] - points[i - 1][0], points[i][1] - points[i - 1][1]
      ));
    }
    const at = distance => {
      let i = 1;
      while (i < samples && lengths[i] < distance) i++;
      const t = (distance - lengths[i - 1]) / (lengths[i] - lengths[i - 1]);
      return points[i - 1].map((v, j) => v + (points[i][j] - v) * t);
    };
    return Array.from({ length: count }, (_, i) => dash(
      ...at(lengths[samples] * i / count),
      ...at(lengths[samples] * (i + 1) / count)
    ));
  };

  const ellipse = (cx, cy, rx, ry, start, end, count) =>
    curve(t => {
      const a = start + (end - start) * t;
      return [cx + rx * Math.sin(a), cy - ry * Math.cos(a)];
    }, count);

  const arc = (cx, cy, r, start, end, count) =>
    ellipse(cx, cy, r, r, start, end, count);

  const ring = (count, radius) => arc(0, 0, radius, 0, TAU, count);

  const quadratic = (p0, p1, p2, count) => curve(t =>
    p0.map((v, i) => (1 - t) ** 2 * v + 2 * (1 - t) * t * p1[i] + t ** 2 * p2[i]),
    count
  );

  const radial = (a, r, h) => ({ x: Math.sin(a) * r, y: -Math.cos(a) * r, a, h });

  const dot = (count, radius) =>
    Array.from({ length: count }, (_, i) => radial(TAU * i / count, radius / 2, radius / 2));

  (window.IconVariants48 ??= []).push(
    {
      by: "codex", icon: "rec",
      name: "Кнопка записи",
      note: "Круглая рамка с плотной точкой в центре.",
      rays: () => [
        ...ring(32, 0.65),
        ...dot(16, 0.25),
      ],
    },
    {
      by: "codex", icon: "rec",
      name: "Микрофон",
      note: "Капсюль микрофона в дуге с небольшой подставкой.",
      rays: () => [
        ...arc(0, -0.47, 0.24, -Math.PI / 2, Math.PI / 2, 5),
        ...line([0.24, -0.47], [0.24, -0.03], 5),
        ...arc(0, -0.03, 0.24, Math.PI / 2, 1.5 * Math.PI, 5),
        ...line([-0.24, -0.03], [-0.24, -0.47], 5),
        ...line([-0.49, -0.21], [-0.49, 0.05], 3),
        ...ellipse(0, 0.05, 0.49, 0.39, Math.PI / 2, 1.5 * Math.PI, 10),
        ...line([0.49, 0.05], [0.49, -0.21], 3),
        ...line([0, 0.44], [0, 0.76], 4),
        ...line([-0.37, 0.76], [0.37, 0.76], 8),
      ],
    },
    {
      by: "codex", icon: "list",
      name: "Список с метками",
      note: "Три строки записей с отдельными маркерами слева.",
      rays: () => [-0.49, 0, 0.49].flatMap((y, i) => [
        ...line([-0.77, y], [-0.61, y], 2),
        ...line([-0.36, y], [i === 2 ? 0.47 : 0.75, y], i === 2 ? 12 : 15),
      ]),
    },
    {
      by: "codex", icon: "list",
      name: "Карточка записей",
      note: "Прямоугольная карточка с двумя строками содержимого.",
      rays: () => [
        ...rectangle(-0.65, -0.73, 0.65, 0.73, 8, 9),
        ...line([-0.37, -0.22], [0.37, -0.22], 8),
        ...line([-0.37, 0.22], [0.24, 0.22], 6),
      ],
    },
    {
      by: "codex", icon: "gear",
      name: "Зубчатое кольцо",
      note: "Восемь зубцов по внешнему контуру и круглое отверстие.",
      rays: () => {
        const points = Array.from({ length: 17 }, (_, i) => {
          const a = TAU * i / 16;
          const r = i % 2 === 0 ? 0.77 : 0.52;
          return [Math.sin(a) * r, -Math.cos(a) * r];
        });
        return [...path(points, Array(16).fill(2)), ...ring(16, 0.26)];
      },
    },
    {
      by: "codex", icon: "gear",
      name: "Регуляторы",
      note: "Три горизонтальных регулятора с ползунками в разных положениях.",
      rays: () => [-0.50, 0, 0.50].flatMap((y, i) => {
        const x = [-0.27, 0.30, -0.10][i];
        const left = [4, 9, 6][i];
        return [
          ...line([-0.76, y], [x - 0.10, y], left),
          ...line([x + 0.10, y], [0.76, y], 13 - left),
          ...line([x, y - 0.18], [x, y + 0.18], 3),
        ];
      }),
    },
    {
      by: "codex", icon: "show",
      name: "Окно с глазом",
      note: "Контур окна и глаз в центре обозначают показ звонка.",
      rays: () => [
        ...rectangle(-0.79, -0.65, 0.79, 0.65, 8, 6),
        ...quadratic([-0.51, 0], [0, -0.56], [0.51, 0], 8),
        ...quadratic([0.51, 0], [0, 0.56], [-0.51, 0], 8),
        ...line([0, -0.12], [0, 0.12], 4),
      ],
    },
    {
      by: "codex", icon: "show",
      name: "Развернуть окно",
      note: "Стрелка в правый верхний угол внутри открытого окна.",
      rays: () => [
        ...rectangle(-0.76, -0.69, 0.76, 0.69, 9, 8),
        ...line([-0.39, 0.34], [0.39, -0.34], 6),
        ...line([-0.04, -0.34], [0.39, -0.34], 4),
        ...line([0.39, -0.34], [0.39, 0.08], 4),
      ],
    },
    {
      by: "codex", icon: "stop",
      name: "Кнопка остановки",
      note: "Квадрат остановки внутри круглого контура.",
      rays: () => [
        ...ring(32, 0.70),
        ...rectangle(-0.28, -0.28, 0.28, 0.28, 4, 4),
      ],
    },
    {
      by: "codex", icon: "stop",
      name: "Положить трубку",
      note: "Горизонтальная изогнутая телефонная трубка для завершения звонка.",
      rays: () => [
        ...ellipse(0, 0.04, 0.78, 0.46, -Math.PI / 2, Math.PI / 2, 18),
        ...line([-0.78, 0.04], [-0.78, 0.31], 2),
        ...line([0.78, 0.04], [0.78, 0.31], 2),
        ...line([-0.78, 0.31], [-0.39, 0.31], 4),
        ...line([0.78, 0.31], [0.39, 0.31], 4),
        ...line([-0.39, 0.31], [-0.30, -0.02], 4),
        ...line([0.39, 0.31], [0.30, -0.02], 4),
        ...quadratic([-0.30, -0.02], [0, -0.22], [0.30, -0.02], 10),
      ],
    },
    {
      by: "codex", icon: "file",
      name: "Лист с уголком",
      note: "Вертикальный документ с загнутым верхним углом.",
      rays: () => [
        ...path([[-0.57, -0.78], [0.20, -0.78], [0.57, -0.41],
          [0.57, 0.78], [-0.57, 0.78], [-0.57, -0.78]], [7, 4, 10, 9, 12]),
        ...path([[0.20, -0.78], [0.20, -0.41], [0.57, -0.41]], [3, 3]),
      ],
    },
    {
      by: "codex", icon: "file",
      name: "Открытая папка",
      note: "Папка с выступом и откинутой передней стенкой.",
      rays: () => [
        ...path([[-0.78, 0.58], [-0.78, -0.56], [-0.26, -0.56],
          [-0.08, -0.32], [0.57, -0.32], [0.57, -0.10]], [8, 4, 2, 5, 2]),
        ...path([[-0.78, 0.58], [-0.51, -0.10], [0.78, -0.10],
          [0.55, 0.58], [-0.78, 0.58]], [5, 9, 5, 8]),
      ],
    },
    {
      by: "codex", icon: "update",
      name: "Загрузка в лоток",
      note: "Стрелка вниз над лотком для загруженного обновления.",
      rays: () => [
        ...line([0, -0.78], [0, 0.31], 11),
        ...path([[-0.37, -0.07], [0, 0.31], [0.37, -0.07]], [5, 5]),
        ...path([[-0.72, 0.12], [-0.72, 0.70], [0.72, 0.70], [0.72, 0.12]],
          [6, 15, 6]),
      ],
    },
    {
      by: "codex", icon: "update",
      name: "Загрузка в круге",
      note: "Стрелка загрузки внутри кольца.",
      rays: () => [
        ...ring(32, 0.72),
        ...line([0, -0.39], [0, 0.35], 8),
        ...path([[-0.30, 0.06], [0, 0.35], [0.30, 0.06]], [4, 4]),
      ],
    },
    {
      by: "codex", icon: "mail",
      name: "Конверт",
      note: "Простой прямоугольный конверт с двумя диагоналями клапана.",
      rays: () => [
        ...rectangle(-0.77, -0.54, 0.77, 0.54, 9, 7),
        ...path([[-0.77, -0.54], [0, 0.09], [0.77, -0.54]], [8, 8]),
      ],
    },
    {
      by: "codex", icon: "mail",
      name: "Сообщение",
      note: "Облачко сообщения с двумя строками и хвостиком.",
      rays: () => [
        ...path([[-0.76, -0.63], [0.76, -0.63], [0.76, 0.40], [0.02, 0.40],
          [-0.49, 0.76], [-0.49, 0.40], [-0.76, 0.40], [-0.76, -0.63]],
          [9, 6, 4, 4, 2, 2, 6]),
        ...line([-0.43, -0.26], [0.43, -0.26], 8),
        ...line([-0.43, 0.04], [0.30, 0.04], 7),
      ],
    },
    {
      by: "agy", icon: "rec",
      name: "Кнопка записи",
      note: "кольцо вокруг плотной точки в центре, классическая клавиша REC",
      rays: () => [
        ...ring(32, 0.68),
        ...dot(16, 0.18),
      ],
    },
    {
      by: "agy", icon: "rec",
      name: "Микрофон",
      note: "капсюль микрофона в полукруглой дужке на стойке",
      rays: () => [
        ...arc(0, -0.46, 0.2, -Math.PI / 2, Math.PI / 2, 7),
        ...line([0.2, -0.46], [0.2, -0.08], 4),
        ...arc(0, -0.08, 0.2, Math.PI / 2, 1.5 * Math.PI, 7),
        ...line([-0.2, -0.08], [-0.2, -0.46], 4),
        ...arc(0, -0.08, 0.5, Math.PI / 2 - 0.12, 1.5 * Math.PI + 0.12, 17),
        ...line([0, 0.42], [0, 0.74], 3),
        ...line([-0.26, 0.74], [0.26, 0.74], 6),
      ],
    },
    {
      by: "agy", icon: "list",
      name: "Список с маркерами",
      note: "три строки записей с круглыми маркерами слева",
      rays: () => [-0.5, 0, 0.5].flatMap((y, i) => [
        ...dot(4, 0.035).map(ray => ({ ...ray, x: ray.x - 0.635, y: ray.y + y })),
        ...line([-0.28, y], [i === 2 ? 0.46 : 0.70, y], i === 2 ? 10 : 13),
      ]),
    },
    {
      by: "agy", icon: "list",
      name: "Папка",
      note: "контур папки с язычком сверху для записей и файлов",
      rays: () => path([
        [-0.74, 0.56], [-0.74, -0.54], [-0.20, -0.54], [-0.02, -0.32],
        [0.74, -0.32], [0.74, 0.56], [-0.74, 0.56],
      ], [10, 5, 3, 7, 9, 14]),
    },
    {
      by: "agy", icon: "gear",
      name: "Шестерёнка с осью",
      note: "шесть парных зубцов на ободе и малое кольцо оси внутри",
      rays: () => Array.from({ length: 6 }, (_, i) => {
        const a = TAU * i / 6;
        return [
          radial(a - 0.11, 0.67, 0.10),
          radial(a + 0.11, 0.67, 0.10),
          ...arc(0, 0, 0.57, a + 0.11, a + TAU / 6 - 0.11, 4),
          ...arc(0, 0, 0.22, a, a + TAU / 6, 2),
        ];
      }).flat(),
    },
    {
      by: "agy", icon: "gear",
      name: "Ползунки",
      note: "две дорожки настроек с круглыми бегунками вразбежку",
      rays: () => [
        ...line([-0.74, -0.35], [-0.41, -0.35], 4),
        ...arc(-0.22, -0.35, 0.19, 0, TAU, 12),
        ...line([-0.03, -0.35], [0.74, -0.35], 8),
        ...line([-0.74, 0.35], [0.03, 0.35], 8),
        ...arc(0.22, 0.35, 0.19, 0, TAU, 12),
        ...line([0.41, 0.35], [0.74, 0.35], 4),
      ],
    },
    {
      by: "agy", icon: "show",
      name: "Перейти к окну",
      note: "открытая рамка окна и стрелка перехода в правый верхний угол",
      rays: () => [
        ...path([[-0.04, -0.56], [-0.66, -0.56], [-0.66, 0.66],
          [0.56, 0.66], [0.56, 0.04]], [6, 11, 11, 6]),
        ...line([-0.10, 0.10], [0.68, -0.68], 6),
        ...line([0.22, -0.68], [0.68, -0.68], 4),
        ...line([0.68, -0.68], [0.68, -0.22], 4),
      ],
    },
    {
      by: "agy", icon: "show",
      name: "Окно звонка",
      note: "окно приложения с живой звуковой волной разговора внутри",
      rays: () => [
        ...rectangle(-0.76, -0.58, 0.76, 0.58, 11, 9),
        ...line([-0.33, -0.13], [-0.33, 0.13], 2),
        ...line([0, -0.27], [0, 0.27], 4),
        ...line([0.33, -0.13], [0.33, 0.13], 2),
      ],
    },
  );
})();
