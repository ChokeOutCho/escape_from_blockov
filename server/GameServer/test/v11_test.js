// [테스트 전용] v11 섬 맵 · 거점 연결표 영토 (game-spec 22장) — test/v11 설정 (실제 맵 map/v11/out/obstacles.bmp)
//  test_territory "LRLRNLNNLRLRN" (거점 순서 A B N1 N3 N2 M1 M3 M2 S1 S5 S2 S4 S3): 중3(M3)만 시작과 달리 중립
//  스폰 = 섹터 (12,6) 중심 (500, 260): 중2(M2) 점령 원(20m) 바로 바깥
// 사용: node v11_test.js [host] [port]
'use strict';
const { REGIONS, T, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10513);

const IDS = ['A', 'B', 'N1', 'N3', 'N2', 'M1', 'M3', 'M2', 'S1', 'S5', 'S2', 'S4', 'S3'];
const POS = [[70, 260], [890, 260], [220, 366], [740, 366], [480, 412], [265, 260], [695, 260], [480, 266], [165, 135], [795, 135], [308, 131], [652, 131], [480, 143]];
const R = Object.fromEntries(IDS.map((id, i) => [id, i]));
const START = 'LRLRNLNNLRLRN'.split('').map(c => c === 'L' ? 0 : c === 'R' ? 1 : 2);

async function waitOwner(bot, r, team, ms) {
  const since = bot.terrSince || 0;
  return bot.wait(T.SC_TERRITORY, m => m.at >= since && m.owner[r] === team, ms);
}
function clearTerr(...bots) { const t = Date.now(); for (const x of bots) { x.drop(T.SC_TERRITORY); x.terrSince = t; } }
function capState(bot, r) { const m = bot.last(T.SC_CAPTURE_STATE, x => x.list.some(e => e.region === r)); return m ? m.list.find(e => e.region === r) : null; }

(async () => {
  console.log('== 입장: 영토 13거점 · 깃발 · 부활 거점');
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && ea.team === 0 && eb && eb.team === 1, '입장 L / R');
  await sleep(300);
  const t0 = a.last(T.SC_TERRITORY);
  check(t0 && t0.owner.length === REGIONS && t0.owner.every((o, i) => o === START[i]), `영토 = test_territory (${t0 && t0.owner.join('')})`);
  const flags = a.all.filter(m => m.type === T.SC_WAR_POINTS && m.kind === 1).flatMap(m => m.list);
  const spawns = a.all.filter(m => m.type === T.SC_WAR_POINTS && m.kind === 2).flatMap(m => m.list);
  check(flags.length === 11 && !flags.some(f => f.region === R.A || f.region === R.B), `깃발 11개 (본진 제외) (${flags.length})`);
  check(flags.every(f => Math.abs(f.x - POS[f.region][0]) < 0.01 && Math.abs(f.z - POS[f.region][1]) < 0.01), '깃발 위치 = 거점(탑) 위치');
  check(spawns.length === 17 && spawns.filter(s => s.region === R.A).length === 3 && spawns.filter(s => s.region === R.B).length === 3,
    `부활 거점 17 (본진마다 3) (${spawns.length})`);
  check(Math.abs(a.x - 500) < 1 && Math.abs(a.z - 260) < 1, `테스트 스폰 (500, 260) (${a.x}, ${a.z})`);

  console.log('== 연결표 인접: R은 중2에 이웃한 자기 연결 영토가 없다 → 점령 못 함');
  await b.walkTo(488, 262);
  await sleep(900);
  const s0 = capState(a, R.M2);
  check(!s0 || s0.progress === 0, `R 혼자 중2 원 안 → 게이지 0 (${s0 && s0.progress})`);

  console.log('== L 점령: 중2 (중1과 이웃) — R이 같이 서 있으면 멈춤, 비키면 점령');
  clearTerr(a, b);
  await a.walkTo(486, 258);
  await sleep(900);
  const s1 = capState(a, R.M2);
  check(!s1 || s1.progress === 0, `L 1 : R 1 → 정지 (${s1 && s1.progress})`);
  await b.walkTo(500, 252);
  const m2 = await waitOwner(a, R.M2, 0, 5000);
  check(m2 !== null, '중2 → L (중립 → 소유 1단계)');

  console.log('== 승리: 중3(B 본진과 이웃)을 차지하면 즉시 승리');
  clearTerr(a, b);
  await a.walkTo(500, 260);
  await a.walkTo(688, 260);
  const res = await b.wait(T.SC_WAR_RESULT, () => true, 8000);
  check(res && res.winner === 0, `L이 중3 점령 → SC_WAR_RESULT 승리 L (${res && res.winner})`);
  const reset = await a.wait(T.SC_WAR_RESET, () => true, 4000);
  check(reset !== null, 'war_result_ms 뒤 SC_WAR_RESET');
  await sleep(300);
  const t1 = a.last(T.SC_TERRITORY);
  check(t1 && t1.owner.every((o, i) => o === START[i]), `초기화 후 영토 = 시작 (${t1 && t1.owner.join('')})`);

  a.close && a.close(); b.close && b.close();
  const f = failures();
  console.log(f === 0 ? 'ALL PASS' : `FAILURES: ${f}`);
  process.exit(f === 0 ? 0 : 1);
})().catch(e => { console.error(e); process.exit(1); });
