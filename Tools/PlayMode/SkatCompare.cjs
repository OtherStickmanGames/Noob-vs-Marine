// From the project root, after SkatLongReport.cjs has processed both series:
// node Tools/PlayMode/SkatCompare.cjs
// --check reads the available finished matches without writing to Docs.
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const root = path.resolve(__dirname, '../..');
const baseline = path.join(root, 'Library/SkatLongMatches');
const repeat = path.join(root, 'Library/SkatRepeatLogs');
const docs = path.join(root, 'Docs/Transport');
const checkOnly = process.argv.includes('--check');
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const fileFor = (folder, i) => path.join(folder, 'map' + i);

// .status, .bin and .tsv may exist during a run or survive an interruption.
// Only an exact mapN.json result and its matching analysis complete a match.
function match(folder, i) {
  const file = fileFor(folder, i);
  const meta = read(file + '.json');
  const a = read(file + '.analysis.json');
  const last = fs.readFileSync(file + '.tsv', 'utf8').trimEnd().split(/\r?\n/).slice(-6);
  if (!a.finished || meta.map !== i || a.map !== i || meta.arena !== a.name ||
      !(meta.seconds >= 300 && meta.seconds < 301) || meta.seconds !== a.meta.seconds ||
      meta.bots !== 22 || meta.warmup !== 10 || meta.slots !== 6 || a.cars.length !== 6 ||
      meta.missed !== 0 || meta.frames <= 0 || meta.frames !== a.frames.n ||
      meta.frames * 40 !== fs.statSync(file + '.bin').size || a.batch.n !== meta.batches ||
      last.length !== 6 || !last.every((row, slot) => {
        const [time, id] = row.split('\t');
        return +time >= 299 && +id === slot;
      })) throw Error('Incomplete or mismatched match: ' + file);
  return a;
}

const outcome = {
  exit: 'Выход водителя', loss: 'Кресло опустело', moved: 'Смещение больше 2 блоков',
  end: 'Конец матча', disabled: 'Потеря хода', arrived: 'Прибытие', waiting: 'Запрос остановки',
  boarding: 'Посадка', crew: 'Ожидание экипажа', missing: 'Машина отсутствует'
};
const order = {
  Advance: 'Наступление', Patrol: 'Патруль', Support: 'Поддержка',
  Defend: 'Защита', Regroup: 'Возврат', None: 'Нет цели'
};
const phase = {Approach:'Подъезд', Align:'Выравнивание', Forward:'Вперёд', Reverse:'Назад'};
const yes = value => value ? 'да' : 'нет';
const summary = [[
  'Карта', 'Замер', 'Разогнались >2 блока/с, стоянок из 6', 'Отъехали ≥12 блоков, стоянок из 6',
  'Поездок ≥12 блоков', 'Общий путь XZ, блоков', 'Прибытий', 'Остановок ≥7 с', 'С выходом водителя',
  'Остановок с исчерпанием поиска', 'Макс. остановка, с', 'Посадок при запрете', 'Простой пустых машин с запретом, машино-с',
  'Кадров', 'P50 кадра, мс', 'P95 кадра, мс', 'P99 кадра, мс', 'Кадров >16,6 мс, %',
  'Пачек поиска', 'P95 пачки, мс', 'Макс. пачки, мс', 'Размер окна', 'Качество', 'Одинаковое окно и качество'
]];
const stops = [[
  'Карта', 'Замер', 'Стоянка', 'ID машины', 'ID водителя', 'Начало, с', 'Конец, с', 'Длительность, с',
  'Среднее X', 'Среднее Y', 'Среднее Z', 'Исход', 'Первая цель X', 'Первая цель Y', 'Первая цель Z',
  'Задачи', 'Манёвры', 'Разъезд', 'Помеха или объезд', 'Расчистка', 'Поиск запасной цели',
  'Новых маршрутов', 'Макс. записей поиска', 'Площадка 8×8 при выходе', 'Запрет посадки замечен', 'Пик кадра, мс'
]];

function append(a, c, current, sameDisplay) {
  // Always take distance, arrivals and exit counts from the paired computation.
  // The archived baseline report predates the displacement counter.
  const series = current ? 'После' : 'До';
  if (c.map !== a.map || c.name !== a.name || c.frames !== a.frames.n ||
      c.holds !== a.stalls.length || c.exits !== a.stalls.filter(h => h.outcome === 'exit').length ||
      c.p95 !== a.frames.p95 || !Number.isInteger(c.away12) ||
      (current && !Number.isInteger(c.blockedBoardings)))
    throw Error('Recompute both samples using SkatLongReport.cjs: ' + a.name);
  summary.push([a.name, series, c.departed, c.away12, c.awayTrips, c.path, c.arrivals, c.holds, c.exits,
    c.reachedCap, c.maxHold, c.blockedBoardings, c.blockedEmptySeconds,
    c.frames, c.median, c.p95, c.p99, c.over, c.batchCount, c.batchP95, c.batchMax,
    c.width + '×' + c.height, c.quality, yes(sameDisplay)]);
  for (const h of a.stalls) {
    const wide = h.exitSearch?.[3];
    stops.push([a.name, series, h.slot, h.car, h.driver, h.start, h.end, h.duration, h.x, h.y, h.z,
      outcome[h.outcome] ?? h.outcome, ...h.goal, h.orders.map(x => order[x] ?? x).join(' → '),
      h.phases.map(x => phase[x] ?? x).join(' / '), yes(h.meeting), yes(h.traffic), yes(h.clear),
      yes(h.recovery), h.plans, h.searchMax >= 0 ? h.searchMax : null, wide >= 0 ? yes(wide) : null,
      current ? yes(h.routeBlocked) : null, h.peak || null]);
  }
}

function csv(rows) {
  const field = v => v == null ? '' : typeof v === 'number' ? String(v).replace('.', ',')
    : '"' + String(v).replaceAll('"', '""') + '"';
  return '\uFEFF' + rows.map(row => row.map(field).join(';')).join('\r\n') + '\r\n';
}

const pending = [];
for (let i = 0; i < 8; i++) {
  const before = match(baseline, i);
  const f = fileFor(repeat, i);
  if (!fs.existsSync(f + '.json') || !fs.existsSync(f + '.comparison.json')) {
    pending.push(before.name);
    continue;
  }
  const after = match(repeat, i);
  const pair = read(f + '.comparison.json');
  append(before, pair.old, false, pair.comparableDisplay);
  append(after, pair.current, true, pair.comparableDisplay);
  if (!pair.comparableDisplay) console.warn('Display settings changed: ' + before.name);
}
console.log('Complete map pairs: ' + (8 - pending.length) + '/8. Stop rows: ' + (stops.length - 1));
if (pending.length) {
  console.log('Awaiting repeat logs: ' + pending.join(', '));
  if (!checkOnly) process.exitCode = 1;
} else if (!checkOnly) {
  fs.mkdirSync(docs, {recursive: true});
  fs.writeFileSync(path.join(docs, 'SkatComparison.csv'), csv(summary));
  fs.writeFileSync(path.join(docs, 'SkatStopComparison.csv'), csv(stops));
}
