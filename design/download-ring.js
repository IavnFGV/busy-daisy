// Exact vessel/arrow download animation reused from design/download.html (see guide.md).
(function () {
const TAU = 2 * Math.PI;
const LOGO_BARS = 24;
const TAIL_PLACE = 15 / LOGO_BARS;
const TAIL = LOGO_BARS;
const INTRO = 1.5;
const APPROACH = .27;
const SWEEP = .82;
const WATER_INTRO = 1.16;
const WATER_MERGE = WATER_INTRO - .50;
const GATHER = .31;
const TAIL_PICKUP = .48;
const MANY_SPLIT = TAIL_PICKUP + WATER_MERGE;
const MANY_GATHER = MANY_SPLIT + SWEEP + GATHER;
const MANY_INTRO = 2.5;
const ARROW_PERIOD = 1.6;
const ARROW_DIP = .045;
const SIM_STEP = 1 / 30;
const FINISH = .9;
const SETTLE = 1.04;
const TOTAL = 300;
const clamp = x => Math.max(0, Math.min(1, x));
const lerp = (a, b, p) => a + (b - a) * p;
const ease = p => p * p * (3 - 2 * p);
const angle = (i, count) => TAU * i / count;

function radial(t, inner, outer, width) {
  const mid = (inner + outer) / 2;
  return { x: Math.sin(t) * mid, y: -Math.cos(t) * mid, a: t - Math.PI / 2, h: (outer - inner) / 2, width };
}

function logoRay(t) {
  const crest = Math.pow(.5 + .5 * Math.cos(3 * t), 1.3);
  return radial(t, 1 - (.15 + .19 * crest), 1, .10);
}

function morph(ray, target, p, arc = 0) {
  const turn = (target.a - ray.a + 9 * Math.PI / 2) % Math.PI - Math.PI / 2;
  const direction = Math.cos(target.a - ray.a) < 0 ? -1 : 1;
  const x = lerp(ray.x, target.x, p);
  const y = lerp(ray.y, target.y, p);
  const bend = Math.sin(Math.PI * p) * arc;
  return {
    x: x - y * bend, y: y + x * bend,
    a: ray.a + turn * p, h: lerp(ray.h, target.h, p),
    width: lerp(ray.width, target.width, p),
    bow: lerp(ray.bow || 0, (target.bow || 0) * direction, p)
  };
}

function stroke(g, ray, color, opacity = 1, from = 0, to = 1, minWidth = g.minWidth) {
  if (opacity <= .01 || to <= from) return;
  const { x, y, a, h, width } = ray;
  const dx = Math.cos(a) * h;
  const dy = Math.sin(a) * h;
  g.globalAlpha = opacity;
  g.strokeStyle = color;
  g.lineWidth = Math.max(width, minWidth);
  g.beginPath();
  g.moveTo(x + dx * (2 * from - 1), y + dy * (2 * from - 1));
  if (ray.bow) g.lineTo(x - Math.sin(a) * ray.bow, y + Math.cos(a) * ray.bow);
  g.lineTo(x + dx * (2 * to - 1), y + dy * (2 * to - 1));
  g.stroke();
}

function shade(g, ray, colors, color, lit, opacity = 1) {
  if (lit < 1) stroke(g, ray, colors.rest, .35 * opacity);
  if (lit > 0) stroke(g, ray, color, lit * opacity);
}

function drawTail(g, colors, p) {
  const target = radial(TAU * TAIL_PLACE, 1.12, 1.26, .10);
  const start = radial(TAU * TAIL_PLACE, 1, 1.04, .045);
  stroke(g, morph(start, target, p), colors.at(TAU * TAIL_PLACE), p);
}

function drawLogo(g, colors) {
  for (let i = 0; i < LOGO_BARS; i++) {
    const a = angle(i, LOGO_BARS);
    stroke(g, logoRay(a), colors.at(a));
  }
  drawTail(g, colors, 1);
}

const ringAngles = Array.from({ length: LOGO_BARS + 1 }, (_, i) =>
  TAU * ((TAIL_PLACE + i / LOGO_BARS) % 1));
const seats = ringAngles.map((a, i) => i === TAIL ? radial(a, 1.12, 1.26, .10) : logoRay(a));
const sweepTimes = ringAngles.map((_, i) => APPROACH + SWEEP * Math.acos(1 - 2 * i / LOGO_BARS) / Math.PI);

function arrowMotion(seconds) {
  const phase = seconds % ARROW_PERIOD;
  return { y: ARROW_DIP * Math.sin(Math.PI * clamp(phase / 1.08)) ** 2,
    band: lerp(-.84, .74, clamp(phase / 1.16)) };
}

function arrowInk(colors, ray, motion) {
  const base = colors.at(TAU * TAIL_PLACE + .9 * ray.y);
  const bright = .32 * ease(clamp(1 - Math.abs(ray.y - motion.band) / .20));
  return mixInk(base, '#ffffff', bright);
}

function fly(from, to, p, curve) {
  const ray = morph(from, to, p);
  const bend = curve * Math.sin(Math.PI * p);
  ray.x -= (to.y - from.y) * bend;
  ray.y += (to.x - from.x) * bend;
  return ray;
}

function waterSeat(i, age) {
  const seat = seats[i];
  const offset = (i === TAIL ? 0 : i / LOGO_BARS) * .28;
  const t = Math.max(0, age - offset);
  const wave = .115 * Math.exp(-5 * t) * Math.sin(22 * t) * (1 - ease(clamp((age - .72) / (SETTLE - .72))));
  const a = ringAngles[i];
  return { ...seat, x: seat.x + Math.sin(a) * wave, y: seat.y - Math.cos(a) * wave, h: seat.h + .27 * wave };
}

function waterEdges(a, time) {
  const wave = .5 + .22 * Math.sin(3 * a + 1.3 * time) + .16 * Math.sin(5 * a - 1.9 * time)
    + .12 * Math.sin(2 * a + .7 * time);
  const inner = .64 + .05 * Math.sin(2 * a - 1.1 * time) + .035 * Math.sin(3 * a + .8 * time);
  return [inner, Math.min(inner + .06 + .36 * wave * wave, 1.06)];
}

function thinDesign(count) {
  const size = count / LOGO_BARS;
  const width = .036 * 72 / count;
  const pieces = Array.from({ length: count }, (_, i) => {
    const child = i % size;
    const offset = (child === 2 ? -1 : child) * TAU / count;
    const group = (Math.floor(i / size) + Number(child === 2)) % LOGO_BARS;
    return { group, parent: ringAngles[group], offset };
  });
  return { count, width, pieces };
}

function branchWidth(width, spread) {
  return lerp(.10, width, ease(clamp(spread * 1.65)));
}

function branchOpacity(offset, spread) {
  // Coincident caps would darken the antialiased edge.
  return offset ? ease(clamp(spread / .36)) : 1;
}

function fromMany(g, colors, design, time) {
  const merge = ease(clamp((time - .50) / (WATER_INTRO - .50)));
  const spread = 1 - merge;
  for (const { parent, offset } of design.pieces) {
    const a = parent + offset * spread;
    const [inner, outer] = waterEdges(a, time);
    const logo = logoRay(parent);
    const width = branchWidth(design.width, spread);
    const ray = radial(a, lerp(inner, Math.hypot(logo.x, logo.y) - logo.h, merge), lerp(outer, 1, merge), width);
    stroke(g, ray, colors.at(a - .04 * spread * Math.sin(3 * a - 3 * time)), branchOpacity(offset, spread));
  }
  drawTail(g, colors, merge);
}

function manyRingRay(piece, width, spread, profile, wave, time) {
  const a = piece.parent + piece.offset * spread;
  const [waterIn, waterOut] = waterEdges(a, time);
  const logo = seats[piece.group];
  return radial(a, lerp(lerp(.76, waterIn, wave), 1 - 2 * logo.h, profile),
    lerp(lerp(.97, waterOut, wave), 1, profile), width);
}

function manyShake(g, colors, design, age) {
  const spread = 1 - ease(clamp(age / WATER_MERGE));
  const homes = seats.map((_, i) => waterSeat(i, age));
  for (const { group, parent, offset } of design.pieces) {
    const home = homes[group];
    const width = branchWidth(design.width, spread);
    const turn = offset * spread;
    const cos = Math.cos(turn);
    const sin = Math.sin(turn);
    const ray = { x: home.x * cos - home.y * sin, y: home.y * cos + home.x * sin,
      a: home.a + turn, h: home.h, width };
    stroke(g, ray, colors.at(parent + turn), branchOpacity(offset, spread));
  }
  stroke(g, homes[TAIL], colors.at(ringAngles[TAIL]));
}

const MANY_TIP = { x: 0, y: .458, a: Math.PI / 2, h: .052, width: .077 };
const MANY_ARMS = [[0, -.62], [-.46, .05], [.46, .05]].map(([x, y]) => ({
  x, dy: y - .51, length: Math.hypot(x, y - .51), a: Math.atan2(y - .51, x)
}));
const MANY_TAIL_IN = .48;
const MANY_FUSE = .032;
const MANY_TAIL_FLIGHT = .17;
const MANY_GAP = .09;
const TIP_Y = MANY_TIP.y + MANY_TIP.h;
const STEM_TOP = TIP_Y + MANY_ARMS[0].dy;
const WING_X = MANY_ARMS[2].x;
const WING_Y = TIP_Y + MANY_ARMS[2].dy;
const ARROW_RADIUS = MANY_TIP.width / 2;
const FILL_TOP = STEM_TOP - ARROW_RADIUS;
const FILL_END = TIP_Y + ARROW_RADIUS / Math.SQRT2;

function capHalfWidth(y, center) {
  return Math.sqrt(Math.max(0, ARROW_RADIUS ** 2 - (y - center) ** 2));
}

function wingSection(y) {
  const slant = ARROW_RADIUS * Math.SQRT2;
  let inner = Math.max(TIP_Y - y - slant, y - TIP_Y);
  let outer = Math.min(TIP_Y - y + slant, y - TIP_Y + 2 * WING_X);
  if (inner > outer) [inner, outer] = [Infinity, -Infinity];
  for (const [x, center] of [[WING_X, WING_Y], [0, TIP_Y]]) {
    if (Math.abs(y - center) > ARROW_RADIUS) continue;
    const half = capHalfWidth(y, center);
    inner = Math.min(inner, x - half);
    outer = Math.max(outer, x + half);
  }
  return [inner, outer];
}

function arrowSlice(y) {
  const stem = capHalfWidth(y, Math.max(STEM_TOP, Math.min(TIP_Y, y)));
  const [inner, outer] = wingSection(y);
  return 2 * (stem + Math.max(0, outer - Math.max(stem, inner)));
}

function arrowFill(end) {
  const slices = 2048;
  const step = (end - FILL_TOP) / slices;
  const areas = new Float64Array(slices + 1);
  for (let i = 1, left = 0; i <= slices; i++) {
    const right = arrowSlice(FILL_TOP + i * step);
    areas[i] = areas[i - 1] + (left + right) * step / 2;
    left = right;
  }
  return share => {
    if (share <= 0) return FILL_TOP;
    if (share >= 1) return end;
    const area = share * areas[slices];
    let low = 0;
    let high = slices;
    while (high - low > 1) {
      const mid = (low + high) >> 1;
      if (areas[mid] <= area) low = mid;
      else high = mid;
    }
    const fraction = (area - areas[low]) / (areas[high] - areas[low]);
    return FILL_TOP + (low + fraction) * step;
  };
}

const fillEdge = arrowFill(FILL_END);
const OUTLINE_WIDTH = .028;
const outlinePoints = (() => {
  const r = ARROW_RADIUS + .025 + OUTLINE_WIDTH / 2;
  const round = .022;
  const side = [];
  function arc(x, y, radius, from, to, steps) {
    for (let i = 0; i <= steps; i++) {
      const a = lerp(from, to, i / steps);
      side.push([x + radius * Math.cos(a), y + radius * Math.sin(a)]);
    }
  }
  // Follow the offset capsules and round the stem-to-wing corner.
  arc(0, STEM_TOP, r, -Math.PI / 2, 0, 5);
  arc(r + round, TIP_Y - (1 + Math.SQRT2) * (r + round), round, Math.PI, Math.PI / 4, 5);
  arc(WING_X, WING_Y, r, -3 * Math.PI / 4, Math.PI / 4, 10);
  arc(0, TIP_Y, r, Math.PI / 4, Math.PI / 2, 3);
  return [...side, ...side.slice(1, -1).reverse().map(([x, y]) => [-x, y])];
})();

function drawArrowBase(g, colors, kind, extent, y, opacity) {
  if (opacity <= 0) return;
  g.beginPath();
  g.strokeStyle = colors.rest;
  if (kind === 'outline') {
    g.globalAlpha = .55 * opacity;
    g.lineWidth = OUTLINE_WIDTH;
    outlinePoints.forEach(([x, p], i) => {
      const height = lerp(TIP_Y, p, extent) + y;
      if (i === 0) g.moveTo(x * extent, height);
      else g.lineTo(x * extent, height);
    });
    g.closePath();
  } else {
    g.globalAlpha = .35 * opacity;
    g.lineWidth = MANY_TIP.width;
    for (const arm of MANY_ARMS) {
      g.moveTo(0, TIP_Y + y);
      g.lineTo(arm.x * extent, TIP_Y + arm.dy * extent + y);
    }
  }
  g.stroke();
}

function clipBelow(g, y) {
  g.beginPath();
  g.rect(-2, y, 4, 4);
  g.clip();
}

function manyArmRay(arm, from, to) {
  const mid = (from + to) / 2;
  return { x: arm.x * mid, y: .51 + arm.dy * mid, a: arm.a,
    h: arm.length * (to - from) / 2, width: MANY_TIP.width };
}

function manyArmCut(arm, extent) {
  return Math.max(0, extent - .092 / arm.length);
}

function manyArrowPose(motion, extent) {
  return { ...motion, y: motion.y - .22 * (1 - extent) };
}

function drawManyArrow(g, colors, extent, motion, tipLast = false, drawRay = null) {
  const pose = manyArrowPose(motion, extent);
  const draw = drawRay ?? (ray => stroke(g, { ...ray, y: ray.y + pose.y }, arrowInk(colors, ray, pose)));
  if (!tipLast) draw(MANY_TIP);
  for (const arm of MANY_ARMS) {
    const end = manyArmCut(arm, extent);
    for (let from = 0; from < end; from += .09) {
      draw(manyArmRay(arm, from, Math.min(from + .09, end)));
    }
    if (extent > 0) draw(manyArmRay(arm, end, extent));
  }
  if (tipLast) draw(MANY_TIP);
}

function manyQuota(share, count) {
  return Math.floor(share * count + 1e-9);
}

function manyTipFlight(tip, tail, p) {
  return fly(tip, tail, p, .26);
}

const VESSEL_INTRO = 2.8;
const NOZZLE_Y = TIP_Y + ARROW_RADIUS;
const vesselFillEdge = arrowFill(NOZZLE_Y);
const STICK_SHARE = 1 / 6;
const STICK_LENGTH = TIP_Y - ARROW_RADIUS - vesselFillEdge(1 - STICK_SHARE);
const VESSEL_STICK = { ...MANY_TIP, y: TIP_Y - STICK_LENGTH / 2, h: STICK_LENGTH / 2 };
const STICK_CORE = { ...VESSEL_STICK, y: TIP_Y - STICK_LENGTH / 4, h: STICK_LENGTH / 4 };
const STICK_ARRIVES = 1.40;
const FOLD_TIME = .30;
const STICK_FILL = .08;
const STICK_FLIGHT = .24;
const VESSEL_FINISH = FOLD_TIME + STICK_FILL + STICK_FLIGHT;
const RIM_CLOSE = .135;
const WING_CLOSE = .087;
const VESSEL_WING_PHASE = .52;
const VESSEL_RIM = ARROW_RADIUS + .025 + OUTLINE_WIDTH / 2;
const RIM_TOP_STEPS = 5;
const DROP_WIDTH = .060;
const DROP_HALF = DROP_WIDTH * .60;
const DROP_SPEED = 4.2;
const DROP_RETRY = .012;

function vesselShape(fold, outline) {
  const age = fold * FOLD_TIME;
  const wingStart = outline ? RIM_CLOSE : 0;
  const axisStart = outline ? RIM_CLOSE + WING_CLOSE : FOLD_TIME * VESSEL_WING_PHASE;
  const wing = 1 - ease(clamp((age - wingStart) / (axisStart - wingStart)));
  const axis = 1 - ease(clamp((age - axisStart) / (FOLD_TIME - axisStart)));
  return { wing, axis, length: lerp(STICK_LENGTH, TIP_Y - STEM_TOP, axis) };
}

function vesselRim(radius, y) {
  const side = [];
  function arc(x, cy, from, to, steps) {
    for (let i = 0; i <= steps; i++) {
      const a = lerp(from, to, i / steps);
      side.push([x + radius * Math.cos(a), cy + radius * Math.sin(a)]);
    }
  }
  arc(0, y + STEM_TOP - TIP_Y, -Math.PI / 2, 0, RIM_TOP_STEPS);
  // The inner offsets meet where both arms are one radius away.
  side.push([radius, y - (1 + Math.SQRT2) * radius]);
  arc(WING_X, y + WING_Y - TIP_Y, -3 * Math.PI / 4, Math.PI / 4, 10);
  // Keep the tip open as the two sides meet on the centerlines.
  side.push([radius * Math.SQRT1_2, y + radius * Math.SQRT1_2]);
  return [...side.slice(1).reverse().map(([x, py]) => [-x, py]), ...side];
}

function drawVessel(g, colors, kind, motion, fold, drained, inlet = 0, closing = false) {
  const y = TIP_Y + motion.y;
  const outline = kind === 'outline';
  const { wing, axis, length } = vesselShape(fold, outline);
  const spread = outline ? 1 - ease(clamp(fold * FOLD_TIME / RIM_CLOSE)) : 0;
  const arms = [length / (TIP_Y - STEM_TOP), wing, wing];
  const width = outline ? lerp(VESSEL_STICK.width, OUTLINE_WIDTH, axis) : MANY_TIP.width;
  const taper = !outline && closing && wing < 1;
  const tint = colors.at(ringAngles[TAIL]);
  g.strokeStyle = colors.rest;
  g.globalAlpha = outline ? .35 + .20 * axis : .35;
  g.lineWidth = width;
  if (spread > 0) {
    const rim = vesselRim(VESSEL_RIM * spread, y);
    function strokeRim(first = 0, end = rim.length) {
      g.beginPath();
      g.moveTo(...rim[first]);
      for (let i = first + 1; i < end; i++) g.lineTo(...rim[i]);
      g.stroke();
    }
    if (inlet > 0) {
      const top = (rim.length - 1) / 2;
      const crown = rim[top - 2][1];
      g.save();
      clipBelow(g, crown);
      strokeRim();
      g.restore();
      g.save();
      g.beginPath();
      g.rect(-2, -2, 4, crown + 2);
      g.clip();
      g.globalAlpha *= 1 - inlet;
      strokeRim(top - RIM_TOP_STEPS - 1, top + RIM_TOP_STEPS + 2);
      g.restore();
    } else {
      strokeRim();
    }
  } else {
    g.beginPath();
    MANY_ARMS.forEach((arm, i) => {
      if (arms[i] === 0 || (taper && i > 0)) return;
      g.moveTo(0, y);
      g.lineTo(arm.x * arms[i], y + arm.dy * arms[i]);
    });
    g.stroke();
  }

  if (taper && wing > 0) {
    g.save();
    // Inside this strip the shaft already covers the wings.
    g.beginPath();
    g.rect(-2, -2, 2 - width / 2, 4);
    g.rect(width / 2, -2, 2 - width / 2, 4);
    g.clip();
    g.beginPath();
    g.lineWidth = width * wing;
    for (const arm of MANY_ARMS.slice(1)) {
      g.moveTo(0, y);
      g.lineTo(arm.x * wing, y + arm.dy * wing);
    }
    g.stroke();
    g.restore();
  }
  if (drained === 1) return;
  const fillWidth = lerp(width, MANY_TIP.width, spread);
  g.save();
  clipBelow(g, vesselFillEdge(drained) + motion.y);
  MANY_ARMS.forEach((arm, i) => {
    const extent = arms[i];
    for (let from = 0; from < extent; from += .09) {
      const ray = manyArmRay(arm, from, Math.min(from + .09, extent));
      stroke(g, { ...ray, y: ray.y + motion.y, width: fillWidth },
        mixInk(tint, arrowInk(colors, ray, motion), axis), 1, 0, 1, 0);
    }
  });
  g.restore();
}

function vesselRoute(a, home) {
  const sweep = ((a % TAU + TAU) % TAU) - Math.PI;
  const direction = Math.sign(sweep) || 1;
  const orbit = sweep - direction * Math.min(Math.abs(sweep), .21);
  const radius = Math.hypot(home.x, home.y);
  function point(turn) {
    const north = Math.min(turn, TAU - turn);
    const r = .689 + .079 * ease(clamp((.55 - north) / .55));
    return { x: r * Math.sin(turn), y: -r * Math.cos(turn) };
  }
  // Sample the curve by distance so the drop follows its tangent.
  const points = [point(Math.PI)];
  points[0].distance = 0;
  function append(next) {
    const last = points.at(-1);
    next.distance = last.distance + Math.hypot(next.x - last.x, next.y - last.y);
    points.push(next);
  }
  if (orbit) {
    for (let i = 1; i <= 80; i++) append(point(Math.PI + orbit * i / 80));
  }
  const dock = points.at(-1);
  const forward = point(Math.PI + orbit + direction * .001);
  const lead = (Math.abs(sweep) < .04 ? .15 : .095) / Math.hypot(forward.x - dock.x, forward.y - dock.y);
  const x1 = dock.x + (forward.x - dock.x) * lead;
  const y1 = dock.y + (forward.y - dock.y) * lead;
  const x2 = home.x * (1 - .057 / radius);
  const y2 = home.y * (1 - .057 / radius);
  for (let i = 1; i <= 40; i++) {
    const p = i / 40;
    const q = 1 - p;
    append({ x: q ** 3 * dock.x + 3 * q ** 2 * p * x1 + 3 * q * p ** 2 * x2 + p ** 3 * home.x,
      y: q ** 3 * dock.y + 3 * q ** 2 * p * y1 + 3 * q * p ** 2 * y2 + p ** 3 * home.y });
  }
  let heading = Math.PI;
  points.forEach((sample, i) => {
    const from = points[Math.max(0, i - 1)];
    const to = points[Math.min(i + 1, points.length - 1)];
    const tangent = i === points.length - 1 ? home.a : Math.atan2(to.y - from.y, to.x - from.x);
    heading += (tangent - heading + 9 * Math.PI / 2) % Math.PI - Math.PI / 2;
    sample.a = heading;
  });
  return { points, length: points.at(-1).distance };
}

function vesselFlightRay(route, p) {
  const distance = route.length * lerp(p, ease(p), .42);
  return { ...vesselRoutePoint(route, distance), width: DROP_WIDTH, h: DROP_HALF };
}

function vesselRoutePoint(route, distance) {
  const { points } = route;
  let low = 0;
  let high = points.length - 1;
  while (high - low > 1) {
    const mid = (high + low) >> 1;
    if (points[mid].distance <= distance) low = mid;
    else high = mid;
  }
  const a = points[low];
  const b = points[high];
  const step = clamp((distance - a.distance) / (b.distance - a.distance));
  return { x: lerp(a.x, b.x, step), y: lerp(a.y, b.y, step),
    a: lerp(a.a, b.a, step) };
}

function makeVesselDesign({ pieces, width, count }) {
  const drops = pieces.map(piece => {
    const a = piece.parent + piece.offset;
    const home = manyRingRay(piece, width, 1, 0, 0, 0);
    return { a, home, route: vesselRoute(a, home) };
  });
  const intro = [];
  const unfoldAt = STICK_ARRIVES + STICK_FILL;
  const batch = count / 12;
  // The first flight fills the stick; each later flight carries a batch of seats.
  for (let first = 0; first < count;) {
    const end = first === 0 ? count * STICK_SHARE : first + batch;
    const start = first === 0 ? STICK_ARRIVES
      : lerp(unfoldAt, VESSEL_INTRO, (first / batch - 2) / 10);
    const arrive = lerp(unfoldAt, VESSEL_INTRO, (end / batch - 2) / 10);
    intro.push({ first, end, start, arrive });
    first = end;
  }
  return { drops, intro, unfoldAt };
}

const vesselDock = p => ease(clamp((p - .81) / .19));
const vesselFlightProgress = (flight, time) => clamp((time - flight.start) / (flight.arrive - flight.start));

function vesselFlightsClear(first, second) {
  const end = first.arrive;
  const clearance = DROP_WIDTH + 2 * DROP_HALF;
  // Bound how far both centers can travel between samples.
  const speed = 1.21 * (first.route.length / (first.arrive - first.start)
    + second.route.length / (second.arrive - second.start));
  for (let time = second.start; time < end;) {
    const a = vesselFlightRay(first.route, vesselFlightProgress(first, time));
    const b = vesselFlightRay(second.route, vesselFlightProgress(second, time));
    const spare = Math.hypot(a.x - b.x, a.y - b.y) - clearance;
    if (spare < .002) return false;
    time += spare / speed;
  }
  return true;
}

function drawVesselDrop(g, colors, drop, p) {
  const opacity = ease(clamp(p / .16)) * (1 - vesselDock(p));
  const tint = mixInk(colors.at(ringAngles[TAIL]), colors.at(drop.a), ease(p));
  stroke(g, vesselFlightRay(drop.route, p), tint, opacity, 0, 1, 0);
}

function drawVesselIntro(g, colors, design, vesselDesign, time, kind) {
  const { drops, intro, unfoldAt } = vesselDesign;
  const split = ease(clamp((time - TAIL_PICKUP) / WATER_MERGE));
  let received = 0;
  for (const { first, end, start, arrive } of intro) {
    const p = 1 - clamp((time - start) / (arrive - start));
    const lit = vesselDock(p);
    received += (end - first) * (1 - ease(clamp(p / .16)));
    for (let i = first; i < end; i++) {
      const { parent, offset } = design.pieces[i];
      const a = parent + offset * split;
      const home = split === 1 ? drops[i].home
        : manyRingRay(design.pieces[i], branchWidth(design.width, split), split, 1 - split, 0, time);
      stroke(g, home, mixInk(colors.rest, colors.at(a), lit),
        lerp(.35, 1, lit) * branchOpacity(offset, split));
    }
    if (p > 0 && p < 1) drawVesselDrop(g, colors, drops[end - 1], p);
  }
  const tint = colors.at(ringAngles[TAIL]);
  if (time < STICK_ARRIVES) {
    const lift = ease(clamp((time - MANY_SPLIT) / (STICK_ARRIVES - MANY_SPLIT)));
    stroke(g, manyTipFlight(STICK_CORE, seats[TAIL], 1 - lift), tint, 1, 0, 1, 0);
  } else if (time <= unfoldAt) {
    stroke(g, morph(STICK_CORE, VESSEL_STICK,
      clamp(received / (design.count * STICK_SHARE))), tint, 1, 0, 1, 0);
  } else {
    const fold = 1 - clamp((time - unfoldAt) / FOLD_TIME);
    drawVessel(g, colors, kind, { y: 0, band: lerp(-2, arrowMotion(0).band, ease(clamp((time - 2.55) / .25))) },
      fold, 1 - received / design.count);
  }
}

const TOP_WIDTH = .031;
const TOP_HALF = .010;
const TOP_GATE = -.75;
const TOP_SPEED = 5.3;

function topRoute(home, turn) {
  const side = Math.sign(turn) || 1;
  const north = Math.abs(turn);
  const join = .46;
  const radius = .70;
  const orbit = a => [side * radius * Math.sin(a), -radius * Math.cos(a)];
  const [x, y] = orbit(join);
  const bend = p => {
    const q = 1 - p;
    return [q ** 3 * x + 3 * q ** 2 * p * (x - side * .15),
      q ** 3 * y + 3 * q ** 2 * p * (y - .074) - 3 * q * p ** 2 * .85 + p ** 3 * TOP_GATE];
  };
  // Join the same curve along each spoke, even near the crown.
  let curveStart = 0;
  if (north < join) {
    let low = 0;
    let high = 1;
    for (let i = 0; i < 32; i++) {
      const mid = (low + high) / 2;
      const [x, y] = bend(mid);
      if (Math.atan2(Math.abs(x), -y) > north) low = mid;
      else high = mid;
    }
    curveStart = north < 1e-8 ? 1 : high;
  }
  const points = [{ x: home.x, y: home.y, distance: 0 }];
  function append([x, y]) {
    const last = points.at(-1);
    const step = Math.hypot(x - last.x, y - last.y);
    if (step > 1e-8) points.push({ x, y, distance: last.distance + step });
  }
  append(north >= join ? orbit(north) : bend(curveStart));
  const approach = points.at(-1).distance;
  if (north >= join) {
    for (let i = 1; i <= 96; i++) append(orbit(lerp(north, join, i / 96)));
  }
  for (let i = 0; i <= 64; i++) append(bend(lerp(curveStart, 1, i / 64)));
  points.forEach((point, i) => {
    const from = points[Math.max(0, i - 1)];
    const to = points[Math.min(i + 1, points.length - 1)];
    point.a = i === points.length - 1 ? Math.PI / 2 : Math.atan2(to.y - from.y, to.x - from.x);
    if (i > 0) point.a = points[i - 1].a + (point.a - points[i - 1].a + 9 * Math.PI / 2) % Math.PI - Math.PI / 2;
  });
  return { points, approach, length: points.at(-1).distance };
}

function makeTopIntro(vesselDesign) {
  const count = vesselDesign.drops.length;
  const drops = vesselDesign.drops.map(({ home, a }) => {
    const turn = Math.round(Math.atan2(home.x, -home.y) * count / TAU);
    const sweep = Math.abs(Math.atan2(Math.sin(a - ringAngles[TAIL]), Math.cos(a - ringAngles[TAIL])));
    return { home, a, turn, depart: 1.41 + .25 * sweep / Math.PI,
      route: topRoute(home, turn * TAU / count) };
  });
  const order = [...drops].sort((a, b) => Math.abs(a.turn) - Math.abs(b.turn) || a.turn - b.turn);
  const capacity = count * 11 / 12;
  order.forEach((drop, i) => {
    drop.enter = lerp(1.785, 2.705, i / (count - 1));
    drop.join = drop.enter - (drop.route.length - drop.route.approach) / TOP_SPEED;
    // The leading cap touches the previous level before adding color.
    drop.surface = vesselFillEdge(clamp(1 - i / capacity));
    drop.land = drop.enter + (drop.surface - TOP_HALF - TOP_WIDTH / 2 - TOP_GATE) / TOP_SPEED;
  });
  return { drops, order, capacity };
}

function topDropRay(drop, time) {
  if (time < drop.depart || time >= drop.land) return null;
  if (time >= drop.enter) {
    return { x: 0, y: TOP_GATE + TOP_SPEED * (time - drop.enter),
      a: Math.PI / 2, h: TOP_HALF, width: TOP_WIDTH };
  }
  const { route } = drop;
  const duration = drop.join - drop.depart;
  const ramp = .020;
  const cruise = (route.approach - TOP_SPEED * ramp / 2) / (duration - ramp / 2);
  const age = time - drop.depart;
  const accel = Math.max(0, age - duration + ramp);
  // Match speeds on the shared curve so neighboring drops keep their spacing.
  const distance = time >= drop.join ? route.length - TOP_SPEED * (drop.enter - time)
    : cruise * age + (TOP_SPEED - cruise) * accel ** 2 / (2 * ramp);
  return { ...vesselRoutePoint(route, distance), h: TOP_HALF, width: TOP_WIDTH };
}

function drawTopIntro(g, colors, design, top, time, kind) {
  const split = ease(clamp((time - TAIL_PICKUP) / WATER_MERGE));
  const unfoldAt = STICK_ARRIVES + STICK_FILL;
  const tint = colors.at(ringAngles[TAIL]);
  for (const [i, drop] of top.drops.entries()) {
    const piece = design.pieces[i];
    const home = split === 1 ? drop.home
      : manyRingRay(piece, branchWidth(design.width, split), split, 1 - split, 0, time);
    const lit = Number(time < drop.depart);
    stroke(g, home, mixInk(colors.rest, colors.at(piece.parent + piece.offset * split), lit),
      lerp(.35, 1, lit) * branchOpacity(piece.offset, split));
  }
  if (time < STICK_ARRIVES) {
    const lift = ease(clamp((time - MANY_SPLIT) / (STICK_ARRIVES - MANY_SPLIT)));
    stroke(g, manyTipFlight(STICK_CORE, seats[TAIL], 1 - lift), tint, 1, 0, 1, 0);
  } else if (time <= unfoldAt) {
    const p = ease(clamp((time - STICK_ARRIVES) / STICK_FILL));
    stroke(g, morph(STICK_CORE, VESSEL_STICK, p), mixInk(tint, colors.rest, p), lerp(1, .35, p), 0, 1, 0);
  } else {
    const fold = 1 - clamp((time - unfoldAt) / FOLD_TIME);
    const received = top.order.filter(drop => time >= drop.land).length;
    const inlet = ease(clamp((.16 - fold) / .16))
      * (1 - ease(clamp((time - top.order.at(-1).land) / .04)));
    const band = lerp(-2, arrowMotion(0).band, ease(clamp((time - 2.55) / .25)));
    drawVessel(g, colors, kind, { y: 0, band }, fold, clamp(1 - received / top.capacity), inlet);
  }
  for (const drop of top.drops) {
    const ray = topDropRay(drop, time);
    if (ray) stroke(g, ray, colors.at(drop.a), 1, 0, 1, 0);
  }
}

function newVesselState(share = 0, count = 72) {
  const landed = manyQuota(share, count);
  return { clock: share > 0 ? .15 : 0, sent: landed, landed, flights: [], next: 0,
    foldAt: share === 1 ? -VESSEL_FINISH - SETTLE : Infinity, foldDip: 0 };
}

function advanceVessel(state, vesselDesign, dt, share, canLaunch, motionAt, pace = 1) {
  const { drops } = vesselDesign;
  const goal = manyQuota(share, drops.length);
  const from = state.clock;
  const until = from + dt;
  while (true) {
    const contact = state.flights[0]?.arrive ?? Infinity;
    const launch = canLaunch && state.sent < goal && state.flights.length < 3
      ? Math.max(state.clock, state.next) : Infinity;
    const event = Math.min(contact, launch);
    if (event > until) break;
    state.clock = event;
    if (event === contact) {
      state.landed = state.flights.shift().end;
      if (state.landed === drops.length) {
        state.foldAt = event;
        state.foldDip = motionAt(event - from).y;
      }
    } else {
      // Batch nearby seats when progress outpaces the flights.
      const end = state.sent + Math.ceil((goal - state.sent) / 4);
      const { route } = drops[end - 1];
      const arrive = Math.max(event + Math.max(.22, route.length / DROP_SPEED) / pace,
        (state.flights.at(-1)?.arrive ?? -Infinity) + .001);
      const candidate = { end, route, start: event, arrive };
      state.next = event + DROP_RETRY;
      if (state.flights.every(flight => vesselFlightsClear(flight, candidate))) {
        state.flights.push(candidate);
        state.sent = end;
      }
    }
  }
  state.clock = until;
}

function drawVesselDownload(g, colors, design, vesselDesign, state, share, time, motion, still, kind, top) {
  if (still ? share === 1 : state.clock >= state.foldAt + VESSEL_FINISH) {
    manyShake(g, colors, design, still ? SETTLE : Math.min(SETTLE, state.clock - state.foldAt - VESSEL_FINISH));
    return;
  }
  if (!still && time < VESSEL_INTRO) {
    if (top) drawTopIntro(g, colors, design, top, time, kind);
    else drawVesselIntro(g, colors, design, vesselDesign, time, kind);
    return;
  }
  const age = Math.max(0, state.clock - state.foldAt);
  const flight = clamp((age - FOLD_TIME - STICK_FILL) / STICK_FLIGHT);
  const profile = ease(flight);
  const landed = still ? manyQuota(share, design.count) : state.landed;
  const flights = still ? [] : state.flights;
  const docking = flights.map(drop => ({ end: drop.end,
    light: vesselDock(vesselFlightProgress(drop, state.clock)) }));
  let batch = 0;
  for (const [i, drop] of vesselDesign.drops.entries()) {
    const home = profile === 0 ? drop.home : manyRingRay(design.pieces[i], design.width, 1, profile, 0, 0);
    if (i === docking[batch]?.end) batch++;
    const lit = i < landed ? 1 : docking[batch]?.light ?? 0;
    stroke(g, home, mixInk(colors.rest, colors.at(drop.a), lit), lerp(.35, 1, lit));
  }
  const folded = clamp(age / FOLD_TIME);
  const stick = VESSEL_STICK;
  const tint = colors.at(ringAngles[TAIL]);
  if (age >= FOLD_TIME + STICK_FILL) {
    const ray = manyTipFlight(stick, seats[TAIL], profile);
    const minWidth = lerp(0, g.minWidth, profile);
    stroke(g, ray, tint, 1, 0, 1, minWidth);
  } else if (age >= FOLD_TIME) {
    const level = stick.h + stick.width / 2;
    const edge = stick.y + lerp(level, -level, ease(clamp((age - FOLD_TIME) / STICK_FILL)));
    g.save();
    g.beginPath();
    g.rect(-2, -2, 4, edge + 2);
    g.clip();
    stroke(g, stick, colors.rest, .35, 0, 1, 0);
    g.restore();
    g.save();
    clipBelow(g, edge);
    stroke(g, stick, tint, 1, 0, 1, 0);
    g.restore();
  } else {
    const pose = state.clock >= state.foldAt ? { ...motion, y: state.foldDip * (1 - ease(folded)) } : motion;
    const drained = still ? share : share * ease(clamp(state.clock / .15));
    drawVessel(g, colors, kind, pose, folded, drained, 0, age > 0);
  }
  for (const drop of flights) {
    drawVesselDrop(g, colors, vesselDesign.drops[drop.end - 1], vesselFlightProgress(drop, state.clock));
  }
}

function rgb(hex) {
  const n = parseInt(hex.slice(1), 16);
  return [n >> 16, (n >> 8) & 255, n & 255];
}

function mixInk(from, to, p) {
  if (p <= 0) return from;
  if (p >= 1) return to;
  const channels = color => color.startsWith('#') ? rgb(color) : color.slice(4, -1).split(',').map(Number);
  const end = channels(to);
  return 'rgb(' + channels(from).map((v, i) => Math.round(lerp(v, end[i], p))).join(',') + ')';
}

function colorRamp(from, to) {
  // WPF blends the scRGB channels, then encodes them as sRGB.
  const linear = byte => byte <= 10 ? byte / (255 * 12.92) : ((byte / 255 + .055) / 1.055) ** 2.4;
  const srgb = v => Math.round(255 * (v <= .0031308 ? 12.92 * v : 1.055 * v ** (1 / 2.4) - .055));
  const start = rgb(from).map(linear);
  const end = rgb(to).map(linear);
  const count = LOGO_BARS * 6;
  const ramp = Array.from({ length: count }, (_, i) => {
    const p = .5 + .5 * Math.sin(angle(i, count));
    return 'rgb(' + start.map((v, j) => srgb(lerp(v, end[j], p))).join(',') + ')';
  });
  return a => ramp[((Math.round(a / TAU * count) % count) + count) % count];
}

  const design = thinDesign(72);
  const vesselDesign = makeVesselDesign(design);
  const topIntro = makeTopIntro(vesselDesign);
  let state = newVesselState(0, design.count);
  let elapsed = 0;
  let live = 0;
  let arrow = Math.random() < 0.5 ? 'pale' : 'outline';
  let fill = Math.random() < 0.5 ? 'tip' : 'top';
  let started = false;
  let settling = false;

  function pickOne(v, choices) {
    return choices.includes(v) ? v : choices[Math.floor(Math.random() * choices.length)];
  }

  function ensurePalette(colors) {
    return {
      rest: colors.rest,
      at: colorRamp(colors.accent, colors.they),
    };
  }

  function reset(share = 0, opts = {}) {
    arrow = pickOne(opts.arrow, ['pale', 'outline']);
    fill = pickOne(opts.fill, ['tip', 'top']);
    state = newVesselState(fill === 'top' && share === 0 ? 0 : share, design.count);
    elapsed = share > 0 ? VESSEL_INTRO : 0;
    live = 0;
    started = true;
    settling = false;
  }

  function jump(share, opts = {}) {
    arrow = pickOne(opts.arrow, ['pale', 'outline']);
    fill = pickOne(opts.fill, ['tip', 'top']);
    state = newVesselState(share, design.count);
    elapsed = VESSEL_INTRO;
    live = 0;
    started = true;
    settling = share >= 1;
  }

  function step(dt, share, running, still) {
    if (!started) return;
    if (still) {
      elapsed = VESSEL_INTRO;
      state = newVesselState(share, design.count);
      settling = share >= 1;
      return;
    }
    const clamped = Math.min(0.05, Math.max(0, dt));
    if (running || elapsed < VESSEL_INTRO) {
      elapsed += clamped;
    }
    if (elapsed >= VESSEL_INTRO && (running || state.flights.length > 0 || state.clock >= state.foldAt)) {
      if (running || share >= 1) live += clamped;
      advanceVessel(state, vesselDesign, clamped, share, running, d => arrowMotion(live + d));
    }
    if (share >= 1 && state.landed === design.count) settling = true;
  }

  function isDone() {
    return settling && state.clock >= state.foldAt + VESSEL_FINISH + SETTLE;
  }

  function draw(canvas, colors, share, still) {
    if (!canvas) return;
    const dpr = Math.max(1, window.devicePixelRatio || 1);
    const css = canvas.getBoundingClientRect().width || Number(canvas.getAttribute('width')) || 210;
    const size = Math.max(1, Math.round(css * dpr));
    if (canvas.width !== size || canvas.height !== size) {
      canvas.width = size;
      canvas.height = size;
    }
    const g = canvas.getContext('2d');
    const center = size / 2;
    const radius = size * 0.37;
    g.setTransform(1, 0, 0, 1, 0, 0);
    g.clearRect(0, 0, size, size);
    g.setTransform(radius, 0, 0, radius, center, center);
    g.lineCap = 'round';
    g.lineJoin = 'round';
    g.minWidth = 3 / radius;

    const palette = ensurePalette(colors);
    if (share === null) {
      drawLogo(g, palette);
      return;
    }
    const motion = arrowMotion(elapsed < VESSEL_INTRO ? 0 : live);
    drawVesselDownload(
      g,
      palette,
      design,
      vesselDesign,
      state,
      share,
      elapsed,
      motion,
      still,
      arrow,
      fill === 'top' ? topIntro : null
    );
  }

  window.DownloadRing = {
    reset,
    jump,
    step,
    draw,
    isDone,
    choice: () => ({ arrow, fill }),
  };
})();
