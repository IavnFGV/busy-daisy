// node scripts/download_frames.cjs > overlay/HandySteno.Tests/download-frames.json
const fs = require('node:fs');
const vm = require('node:vm');
const html = fs.readFileSync('design/download.html', 'utf8');
const model = html.slice(html.indexOf('const TAU'), html.indexOf('const drawings'));

function frame(draw) {
  const strokes = [];
  const stack = [];
  let clip, path, boxes;
  const g = {
    minWidth: 3 / (192 / 2 / 1.34),
    globalAlpha: 1, lineWidth: 1, strokeStyle: '#000000',
    beginPath() { path = []; boxes = []; },
    moveTo(x, y) { path.push([[x, y]]); },
    lineTo(x, y) { path.at(-1).push([x, y]); },
    rect(x, y, w, h) { boxes.push([x, y, x + w, y + h]); },
    clip() { clip = boxes; },
    stroke() {
      const ink = this.strokeStyle.startsWith('#')
        ? parseInt(this.strokeStyle.slice(1), 16)
        : this.strokeStyle.slice(4, -1).split(',').map(Number).reduce((a, b) => 256 * a + b);
      strokes.push([path, this.lineWidth, this.globalAlpha, ink, clip ?? []]);
    },
    save() { stack.push([this.globalAlpha, this.lineWidth, this.strokeStyle, clip]); },
    restore() { [this.globalAlpha, this.lineWidth, this.strokeStyle, clip] = stack.pop(); }
  };
  draw(g);
  return strokes;
}

function summarize(strokes) {
  const sums = Array(12).fill(0);
  strokes.forEach(([paths, width, opacity, ink, clips], i) => {
    const weight = i + 1;
    sums[0]++;
    sums[1] += width * weight;
    sums[2] += opacity * weight;
    sums[3] += (ink >> 16) * weight;
    sums[4] += ((ink >> 8) & 255) * weight;
    sums[5] += (ink & 255) * weight;
    for (const [j, path] of paths.entries()) {
      sums[6]++;
      for (const [k, [x, y]] of path.entries()) {
        sums[7]++;
        const n = weight * (j + 1) * (k + 1);
        sums[8] += n * x;
        sums[9] += n * y;
      }
    }
    for (const rect of clips) {
      sums[10]++;
      sums[11] += weight * rect.reduce((a, v, j) => a + (j + 1) * v, 0);
    }
  });
  return sums.map(n => Number(n.toFixed(8)));
}

const frames = vm.runInNewContext(`${model}
  const design = thinDesign(72), vessel = makeVesselDesign(design), top = makeTopIntro(vessel);
  const colors = { at: colorRamp('#2b46c4', '#00808c'), rest: '#635d57' };
  const times = [0, 23, 39, 45, 54, 72, 81, 85, 91, 109, 124, 152, 163, 183, 199, 215, 227, 241, 252, 270, 294, 360];
  const frames = [];
  for (const arrow of ['pale', 'outline']) for (const fill of ['tip', 'top']) {
    const state = newVesselState();
    let time = 0, live = 0;
    for (let step = 0; step <= times.at(-1); step++) {
      const share = step >= 156 ? 1 : .56;
      if (step > 0) {
        time += SIM_STEP;
        const dt = Math.min(SIM_STEP, time - VESSEL_INTRO);
        if (dt > 0) {
          advanceVessel(state, vessel, dt, share, true, offset => arrowMotion(live + (share < 1 ? offset : 0)));
          if (share < 1) live += dt;
        }
      }
      if (!times.includes(step)) continue;
      const motion = arrowMotion(time < VESSEL_INTRO ? 0 : live);
      frames.push({ arrow, fill, step, still: false, numbers: summarize(frame(g =>
        drawVesselDownload(g, colors, design, vessel, state, share, time, motion, false, arrow, fill === 'top' ? top : null))) });
    }
    for (const step of [0, 360]) {
      const share = step === 0 ? .56 : 1;
      frames.push({ arrow, fill, step, still: true, numbers: summarize(frame(g =>
        drawVesselDownload(g, colors, design, vessel, newVesselState(share), share, VESSEL_INTRO, arrowMotion(0), true, arrow, top))) });
    }
  }
  frames;
`, { frame, summarize });
process.stdout.write('[\n' + frames.map(frame => '  ' + JSON.stringify(frame)).join(',\n') + '\n]\n');
