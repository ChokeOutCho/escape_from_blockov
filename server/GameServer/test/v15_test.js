// [테스트 전용] v15 탄 높이 판정 (game-spec 27장) — test/v15 설정 (test/v13과 같고 기본 무기 = 1 권총, 포트 10517)
//  스폰 = 섹터 (5,9) 중심 (220, 380). 근처 모래주머니 (229, 375) 6x4 → x 226~232, z 373~377, 윗면 1.0m
//  탄 높이(d) = 사수 발 + 1.3 + Slope/100 x d, 몸통 = [대상 발 - 0.3, 대상 발 + 2.3], 바닥·낮은 엄폐물에서 멈춤
// 사용: node v15_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10517);

(async () => {
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && eb && eb.result === 0, '입장 (프로토콜 v15)');
  await sleep(300);

  const mv = (bot, x, z, t) => { bot.x = x; bot.z = z; bot.send(new W(T.CS_MOVE).f(x).f(z).f(0).f(0).f(0).u16(++bot.moveSeq).u32((t === undefined ? bot.serverNow() : t) >>> 0)); };
  const walk = async (bot, x, z) => { for (;;) { const dx = x - bot.x, dz = z - bot.z, d = Math.hypot(dx, dz); if (d < 0.01) break; const s = Math.min(1, d); mv(bot, bot.x + dx / d * s, bot.z + dz / d * s); await sleep(100); } };
  // 기울기를 실어 쏘고 비행 시간 뒤 명중 보고 → SC_DAMAGE를 기다린다
  const shoot = async (slope, label, expectHit) => {
    await sleep(320);       // 권총 연사 250ms
    b.drop(T.SC_DAMAGE); b.drop(T.SC_FIRE);
    const dx = b.x - a.x, dz = b.z - a.z, d = Math.hypot(dx, dz);
    const seq = ++a.shotSeq;
    a.send(new W(T.CS_FIRE).u32(seq).u8(1).f(a.x).f(a.z).f(dx / d).f(dz / d).u32(a.serverNow() - 60).u8(0).u8(slope & 0xff));
    const f = await b.wait(T.SC_FIRE, m => m.seq === seq, 800);
    await sleep(Math.ceil(d / 100 * 1000) + 40);
    a.send(new W(T.CS_HIT_REPORT).u8(1).u32(seq).u8(0).u32(eb.id).f(b.x - dx / d * 0.4).f(b.z - dz / d * 0.4));
    const dm = await b.wait(T.SC_DAMAGE, m => m.victim === eb.id && m.seq === seq, 500);
    check(expectHit ? dm !== null : dm === null, `${label} → ${dm ? `명중 ${dm.dmg}` : '명중 없음'}`);
    return f;
  };

  await walk(a, 212, 380);
  await walk(b, 220, 380);
  await sleep(300);

  console.log('== 같은 높이 (거리 8m)');
  const f0 = await shoot(0, 'Slope 0: 탄 높이 1.3m (몸통 -0.3~2.3)', true);
  check(f0 && f0.slope === 0, `SC_FIRE.Slope = ${f0 && f0.slope}`);
  const f1 = await shoot(40, 'Slope +40: 8m에서 4.5m (머리 위로 지나감)', false);
  check(f1 && f1.slope === 40, `SC_FIRE.Slope = ${f1 && f1.slope} (관찰자도 같은 기울기)`);
  await shoot(-10, 'Slope -10: 8m에서 0.5m (발목)', true);
  await shoot(-30, 'Slope -30: 4.3m에서 바닥에 닿아 멈춤', false);
  const f2 = await shoot(100, 'Slope +100 → 서버가 +60으로 자름: 8m에서 6.1m', false);
  check(f2 && f2.slope === 60, `범위 밖 Slope는 잘라서 전달: ${f2 && f2.slope}`);
  check(!a.all.find(m => m.type === T.SC_KICK), '높이 불일치 명중 보고는 위반으로 세지 않음 (킥 없음)');

  console.log('== 높은 곳에서 쏘기: A가 모래주머니(1.0m) 위 → B는 바닥 (거리 8m)');
  await walk(a, 224, 375);
  await sleep(200);
  const t0 = a.serverNow() - 40;
  a.send(new W(T.CS_JUMP).f(a.x).f(a.z).u32(t0 >>> 0));
  const path1 = [225, 226.5, 228, 229, 229.5, 229.5, 229.5];
  for (let k = 0; k < path1.length; k++) { mv(a, path1[k], 375, t0 + 100 * (k + 1)); await sleep(100); }
  await sleep(300);
  const ya = b.last(T.SC_MOVE, m => m.id === ea.id);
  check(ya && ya.y === 1.0, `A 발 높이 ${ya && ya.y}`);
  await walk(b, 229.5, 383);
  await sleep(300);
  await shoot(10, 'Slope +10: 1.0 + 1.3 + 0.8 = 3.1m (머리 위)', false);
  await shoot(-10, 'Slope -10: 2.3 - 0.8 = 1.5m (몸통)', true);

  a.close(); b.close();
  console.log(failures() ? `FAIL ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})();
