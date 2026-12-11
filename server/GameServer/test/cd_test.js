// [테스트 전용] 2026-12-12 무기별 쿨타임 (탄창·재장전 대신, weapons.txt intervalMs) — test/cd 설정 (v15와 같고 권총 720ms, 포트 10518)
//  서버: 쿨타임 400ms 이상 무기는 슬롯마다 다음 가능 시각을 두고, 250ms보다 일찍 온 사격은 위반 없이 버린다
// 사용: node cd_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10518);

(async () => {
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && eb && eb.result === 0, '입장');
  await sleep(300);
  const mv = (bot, x, z) => { bot.x = x; bot.z = z; bot.send(new W(T.CS_MOVE).f(x).f(z).f(0).f(0).f(0).u16(++bot.moveSeq).u32(bot.serverNow() >>> 0)); };
  const walk = async (bot, x, z) => { for (;;) { const dx = x - bot.x, dz = z - bot.z, d = Math.hypot(dx, dz); if (d < 0.01) break; const s = Math.min(1, d); mv(bot, bot.x + dx / d * s, bot.z + dz / d * s); await sleep(100); } };
  await walk(a, 212, 380);
  await walk(b, 220, 380);
  await sleep(1500);

  // 쏘고 바로 명중 보고 → SC_FIRE(방송)·SC_DAMAGE 여부
  const fire = async () => {
    const dx = b.x - a.x, dz = b.z - a.z, d = Math.hypot(dx, dz);
    const seq = ++a.shotSeq;
    a.send(new W(T.CS_FIRE).u32(seq).u8(1).f(a.x).f(a.z).f(dx / d).f(dz / d).u32(a.serverNow() - 60).u8(0).u8(0));
    setTimeout(() => a.send(new W(T.CS_HIT_REPORT).u8(1).u32(seq).u8(0).u32(eb.id).f(b.x - dx / d * 0.4).f(b.z - dz / d * 0.4)), Math.ceil(d / 100 * 1000) + 40);
    return seq;
  };
  const got = async (seq) => !!(await b.wait(T.SC_FIRE, m => m.seq === seq, 400));

  b.drop(T.SC_FIRE);
  const s0 = await fire();
  check(await got(s0), '첫 발 (쿨타임 없음) → 발사');
  const s1 = await fire();          // 첫 발 바로 뒤 → 720 - 250 = 470ms보다 이르다
  check(!(await got(s1)), '쿨타임 중(첫 발 바로 뒤) 사격 → 버림');
  await sleep(150);
  const s2 = await fire();          // 첫 발 + 약 560ms (예정 720보다 250ms 안쪽으로 이르면 받는다)
  check(await got(s2), '쿨타임 뒤 사격 → 발사');
  await sleep(500);
  check(!a.all.find(m => m.type === T.SC_KICK), '버린 사격은 위반이 아님 (킥 없음)');
  console.log(failures() ? `FAIL ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})();
