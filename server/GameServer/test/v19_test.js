// [테스트 전용] v19 (game-spec 32장): 슬라이딩 최대 16 m/s(걷기 5 × 3.2), 구르기 9m를 0.6초에 (1/3 시간에 절반, 2/3에 나머지) — test/v19 설정 (v17과 같은 맵·스폰, 포트 10522)
// 사용: node v19_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10522);

(async () => {
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && eb && eb.result === 0, '입장');
  await sleep(300);
  const mv = (bot, x, z, vx = 0, vz = 0) => { bot.x = x; bot.z = z; bot.send(new W(T.CS_MOVE).f(x).f(z).f(vx).f(vz).f(0).u16(++bot.moveSeq).u32(bot.serverNow() >>> 0)); };
  const walk = async (bot, x, z) => { for (;;) { const dx = x - bot.x, dz = z - bot.z, d = Math.hypot(dx, dz); if (d < 0.01) break; const s = Math.min(0.6, d); mv(bot, bot.x + dx / d * s, bot.z + dz / d * s); await sleep(100); } };
  await walk(a, 212, 380);
  await walk(b, 220, 380);
  await sleep(1500);

  const corrected = () => !!a.all.find(m => m.type === T.SC_CORRECT);
  // 1. 16 m/s 슬라이딩 (100ms마다 1.6m) → 보정 없음
  a.drop(T.SC_CORRECT); a.all = a.all.filter(m => m.type !== T.SC_CORRECT);
  for (let i = 1; i <= 4; i++) { mv(a, 212, 380 + 1.6 * i, 0, 16); await sleep(100); }
  await sleep(100);
  check(!corrected(), '16 m/s 이동 → 보정 없음');
  // 2. 구르기: 9m. 구르는 0.6초 동안의 이동은 무시하고, 끝난 뒤 이동은 받는다
  await sleep(400);
  const roll = async (dz) => { b.drop(T.SC_MOVE); const t0 = a.serverNow(); a.send(new W(T.CS_ROLL).f(a.x).f(a.z).f(0).f(dz).u32(t0 >>> 0)); return t0; };
  const z0 = a.z;
  await roll(-1);
  await sleep(350);
  mv(a, 212, z0 - 0.5, 0, 0);                 // 구르기 중 (0.35초): 버려져야 한다
  await sleep(120);
  check(!(await b.wait(T.SC_MOVE, m => m.id === a.id, 30)), '구르기 0.35초 시점의 이동 → 버림');
  await sleep(200);
  mv(a, 212, z0 - 9, 0, 0);                   // 끝난 뒤 도착점
  check(!!(await b.wait(T.SC_MOVE, m => m.id === a.id && Math.abs(m.z - (z0 - 9)) < 0.1, 500)), '0.7초 뒤 도착점(9m) 이동 → 받음');
  check(!corrected(), '구르기 뒤 보정 없음');
  // 3. 21 m/s → 위반(보정)
  await sleep(300);
  mv(a, 212, a.z + 1.9, 0, 21);
  await sleep(300);
  check(corrected(), '21 m/s 이동 → 보정');
  check(!a.all.find(m => m.type === T.SC_KICK), '킥 없음');
  console.log(failures() ? `FAIL ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})();
