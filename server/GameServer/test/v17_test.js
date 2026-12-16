// [테스트 전용] v17 슬라이딩 (game-spec 30장) — test/v17 설정 (cd와 같고 move_speed 7, sprint_multiplier 2 = 슬라이딩 최대 14 m/s, 포트 10520)
//  서버: 14 m/s 이동은 정상, 15.4 m/s 초과는 위반(보정). 마지막 이동 속도가 걷기 × 1.3(9.1 m/s)을 넘는 동안의 사격은 위반 없이 버린다
// 사용: node v17_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10520);

(async () => {
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && eb && eb.result === 0, '입장');
  await sleep(300);
  const mv = (bot, x, z, vx = 0, vz = 0) => { bot.x = x; bot.z = z; bot.send(new W(T.CS_MOVE).f(x).f(z).f(vx).f(vz).f(0).u16(++bot.moveSeq).u32(bot.serverNow() >>> 0)); };
  const walk = async (bot, x, z) => { for (;;) { const dx = x - bot.x, dz = z - bot.z, d = Math.hypot(dx, dz); if (d < 0.01) break; const s = Math.min(0.7, d); mv(bot, bot.x + dx / d * s, bot.z + dz / d * s); await sleep(100); } };
  await walk(a, 212, 380);
  await walk(b, 220, 380);
  await sleep(1500);

  const fire = () => {
    const dx = b.x - a.x, dz = b.z - a.z, d = Math.hypot(dx, dz);
    const seq = ++a.shotSeq;
    a.send(new W(T.CS_FIRE).u32(seq).u8(1).f(a.x).f(a.z).f(dx / d).f(dz / d).u32(a.serverNow() - 60).u8(0).u8(0));
    return seq;
  };
  const got = async (seq) => !!(await b.wait(T.SC_FIRE, m => m.seq === seq, 400));

  // 1. 14 m/s 슬라이딩 (100ms마다 1.4m, z 방향 왕복) → 보정 없음
  a.drop(T.SC_CORRECT);
  for (let i = 1; i <= 5; i++) { mv(a, 212, 380 + 1.4 * i, 0, 14); await sleep(100); }
  check(!a.all.find(m => m.type === T.SC_CORRECT), '14 m/s 이동 → 보정 없음');
  // 2. 슬라이딩 중 사격 → 버림
  b.drop(T.SC_FIRE);
  const s1 = fire();
  check(!(await got(s1)), '14 m/s 이동 직후 사격 → 버림');
  // 3. 걷기 속도로 느려진 뒤 사격 → 발사 (쿨타임 720ms 지난 뒤)
  for (let i = 4; i >= 0; i--) { mv(a, 212, 380 + 1.4 * i, 0, -7); await sleep(200); }
  mv(a, 212, 380, 0, 0);
  await sleep(150);
  const s2 = fire();
  check(await got(s2), '멈춘 뒤 사격 → 발사');
  // 4. 17 m/s 이동 → 위반(보정)
  await sleep(300);
  a.drop(T.SC_CORRECT);
  mv(a, 212, 381.7, 0, 17);
  check(!!(await a.wait(T.SC_CORRECT, () => true, 500)), '17 m/s 이동 → 보정');
  await sleep(300);
  check(!a.all.find(m => m.type === T.SC_KICK), '킥 없음');
  console.log(failures() ? `FAIL ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})();
