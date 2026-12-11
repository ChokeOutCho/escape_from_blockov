// [테스트 전용] v13 곡사·폭발·넉백 (game-spec 25장) — test/v13 설정 (기본 무기 = 6 유탄발사기, 수류탄 3개)
//  스폰 = 섹터 (5,9) 중심 (220, 380). z = 380 줄은 x 183~239가 비어 있다
// 사용: node v13_blast_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10514);
const GL = 6, GRENADE = 7;

(async () => {
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && eb && eb.result === 0, '입장');
  console.log(`  (시계 추정 핑 왕복 A ${a.rtt}ms, B ${b.rtt}ms)`);
  const inv0 = a.last(T.SC_INVENTORY);
  check(inv0 && inv0.grenades === 3, `입장 수류탄 3개 (${inv0 && inv0.grenades})`);
  await sleep(300);

  let seq = 0;
  const mv = (bot, x, z) => { bot.x = x; bot.z = z; bot.send(new W(T.CS_MOVE).f(x).f(z).f(0).f(0).f(0).u16(++bot.moveSeq).u32(bot.serverNow() >>> 0)); };
  const walk = async (bot, x, z) => { for (;;) { const dx = x - bot.x, dz = z - bot.z, d = Math.hypot(dx, dz); if (d < 0.01) break; const s = Math.min(1, d); mv(bot, bot.x + dx / d * s, bot.z + dz / d * s); await sleep(100); } };
  const lob = (bot, wid, tx, tz, s) => bot.send(new W(T.CS_LOB).u32(s).u8(wid).f(bot.x).f(bot.z).f(tx).f(tz).u32(bot.serverNow() >>> 0));

  // A는 서쪽으로 8m, B는 그 자리 (220, 380 근처)
  await walk(a, 212, 380);
  await walk(b, 220, 380);
  await sleep(300);

  console.log('== 수류탄: B 발밑으로 투척 → 비행 + 1.2초 뒤 폭발, B 피해·넉백');
  a.drop(T.SC_EXPLOSION); b.drop(T.SC_LOB); b.drop(T.SC_DAMAGE); b.drop(T.SC_KNOCKBACK);
  const t0 = Date.now();
  lob(a, GRENADE, b.x, b.z, ++seq);
  const lb = await b.wait(T.SC_LOB, m => m.shooter === ea.id, 800);
  check(lb && lb.weapon === GRENADE && Math.abs(lb.tx - b.x) < 0.3 && lb.fuse === 1200, `B가 SC_LOB 수신 (착탄 ${lb && lb.tx.toFixed(1)}, 비행 ${lb && lb.flight}ms, 지연 ${lb && lb.fuse}ms)`);
  const inv1 = await a.wait(T.SC_INVENTORY, m => m.grenades === 2, 800);
  check(inv1 !== null, '수류탄 3 → 2');
  const ex = await a.wait(T.SC_EXPLOSION, () => true, 3500);
  const el = Date.now() - t0;
  check(ex && Math.abs(ex.radius - 4.5) < 0.05 && el >= 1700 && el <= 2600, `SC_EXPLOSION 반경 ${ex && ex.radius}, ${el}ms 뒤 (비행 ${lb && lb.flight} + 1200)`);
  const dm = await b.wait(T.SC_DAMAGE, m => m.victim === eb.id, 500);
  check(dm && dm.dmg >= 70 && dm.dmg <= 90 && dm.attacker === ea.id, `B 폭발 피해 ${dm && dm.dmg} (중심 90, 높이 차 0.7m 감쇠)`);
  const kb = await b.wait(T.SC_KNOCKBACK, m => m.id === eb.id, 500);
  const kd = kb ? Math.hypot(kb.ex - kb.sx, kb.ez - kb.sz) : 0;
  check(kb && kd > 3 && kd <= 6 && kb.dur === 300, `B 넉백 ${kd.toFixed(2)}m (6 × (1 − d/R)), ${kb && kb.dur}ms`);
  const dmA = a.all.find(m => m.type === T.SC_DAMAGE && m.victim === ea.id);
  check(!dmA, 'A(8m 밖)는 피해 없음');
  if (kb) { b.x = kb.ex; b.z = kb.ez; }
  await sleep(500);

  console.log('== 수류탄: 내 발밑 → 내 피해 50%');
  a.drop(T.SC_DAMAGE);
  lob(a, GRENADE, a.x, a.z, ++seq);
  const dmSelf = await a.wait(T.SC_DAMAGE, m => m.victim === ea.id, 3000);
  check(dmSelf && dmSelf.dmg >= 35 && dmSelf.dmg <= 45, `자기 폭발 피해 ${dmSelf && dmSelf.dmg} (90 × 감쇠 × 0.5)`);
  const kbSelf = await a.wait(T.SC_KNOCKBACK, m => m.id === ea.id, 500);
  check(kbSelf !== null, '나도 밀려난다 (본인에게 SC_KNOCKBACK)');
  if (kbSelf) { a.x = kbSelf.ex; a.z = kbSelf.ez; }
  await sleep(500);
  // 밀려난 뒤 첫 이동은 도착점 기준 → 도착점에서 그대로 움직이면 보정 없음
  const nc = a.all.filter(m => m.type === T.SC_CORRECT).length;
  mv(a, a.x, a.z); await sleep(150); mv(a, a.x + 0.5, a.z); await sleep(200);
  check(a.all.filter(m => m.type === T.SC_CORRECT).length === nc, '넉백 도착점에서 이어서 이동 → 보정 없음');

  console.log('== 사거리 밖 투척 → 거부 (lob:range)');
  b.drop(T.SC_LOB);
  lob(a, GRENADE, a.x + 40, a.z, ++seq);
  check((await b.wait(T.SC_LOB, () => true, 600)) === null, '40m (사거리 22) → SC_LOB 없음');

  console.log('== 마지막 수류탄 사용 → 0개면 거부 + 인벤토리 보정');
  lob(a, GRENADE, a.x + 3, a.z, ++seq);
  await a.wait(T.SC_INVENTORY, m => m.grenades === 0, 800);
  await sleep(900);
  a.drop(T.SC_INVENTORY); b.drop(T.SC_LOB);
  lob(a, GRENADE, a.x + 3, a.z, ++seq);
  const invFix = await a.wait(T.SC_INVENTORY, m => m.grenades === 0, 800);
  check(invFix !== null && (await b.wait(T.SC_LOB, () => true, 400)) === null, '수류탄 0 → SC_INVENTORY(0), SC_LOB 없음');
  await sleep(3500);     // 남은 폭발이 끝나기를 기다린다

  console.log('== 유탄 직사: 명중 보고 → 그 자리에서 폭발');
  await walk(a, 212, 380);
  await walk(b, 220, 380);
  await sleep(400);
  a.drop(T.SC_EXPLOSION); b.drop(T.SC_DAMAGE);
  let shot = ++a.shotSeq;
  const dx = (b.x - a.x), dz = (b.z - a.z), d = Math.hypot(dx, dz);
  a.send(new W(T.CS_FIRE).u32(shot).u8(GL).f(a.x).f(a.z).f(dx / d).f(dz / d).u32(a.serverNow() - 60).u8(0).u8(0));
  await sleep(d / 35 * 1000 + 30);
  a.send(new W(T.CS_HIT_REPORT).u8(1).u32(shot).u8(0).u32(eb.id).f(b.x - dx / d * 0.4).f(b.z - dz / d * 0.4));
  const ex2 = await a.wait(T.SC_EXPLOSION, () => true, 600);
  check(ex2 && Math.abs(ex2.x - (b.x - dx / d * 0.4)) < 0.1 && ex2.weapon === GL, `명중 지점에서 폭발 (${ex2 && ex2.x.toFixed(2)})`);
  const dm2 = await b.wait(T.SC_DAMAGE, m => m.victim === eb.id, 500);
  check(dm2 && dm2.dmg >= 70, `직격 폭발 피해 ${dm2 && dm2.dmg}`);
  await sleep(800);
  check(a.all.filter(m => m.type === T.SC_EXPLOSION && m.weapon === GL).length === 1, '예약된 벽 폭발은 취소 (폭발 1번)');

  console.log('== 유탄 직사: 빗나가면 벽·사거리 끝에서 폭발');
  a.send(new W(T.CS_RELOAD).u8(GL));
  await sleep(2700);
  a.drop(T.SC_EXPLOSION);
  shot = ++a.shotSeq;
  a.send(new W(T.CS_FIRE).u32(shot).u8(GL).f(a.x).f(a.z).f(-1).f(0).u32(a.serverNow() - 60).u8(0).u8(0));
  const ex3 = await a.wait(T.SC_EXPLOSION, () => true, 2000);
  check(ex3 && ex3.x < a.x - 5 && ex3.x >= a.x - 30.1, `서쪽으로 쏜 유탄이 벽/사거리 끝에서 폭발 (x ${ex3 && ex3.x.toFixed(1)}, 서쪽 183에 벽)`);

  console.log('== 유탄 곡사');
  a.send(new W(T.CS_RELOAD).u8(GL));
  await sleep(2700);
  a.drop(T.SC_EXPLOSION); b.drop(T.SC_LOB);
  lob(a, GL, a.x + 12, a.z, ++a.shotSeq);
  const lb2 = await b.wait(T.SC_LOB, m => m.weapon === GL, 800);
  check(lb2 && lb2.fuse === 0 && lb2.flight > 600 && lb2.flight < 1400, `SC_LOB 유탄 (비행 ${lb2 && lb2.flight}ms, 지연 0)`);
  const ex4 = await a.wait(T.SC_EXPLOSION, m => m.weapon === GL, 2000);
  check(ex4 && Math.abs(ex4.x - (a.x + 12)) < 0.3, `착탄 지점 폭발 (${ex4 && ex4.x.toFixed(1)})`);

  console.log('== 곡사는 높이 지나면 벽을 넘어간다 (2026-12-11)');
  // 시작 (212, 380) → 목표 (187, 384): 사이에 x 201~204 · z 381~384 벽. 거리 25.3m, 꼭대기 8.9m → 벽 위 약 8.6m(> 7m)로 넘어간다
  a.send(new W(T.CS_RELOAD).u8(GL));
  await sleep(2700);
  a.drop(T.SC_EXPLOSION);
  lob(a, GL, a.x - 25, a.z + 4, ++a.shotSeq);
  const ex5 = await a.wait(T.SC_EXPLOSION, m => m.weapon === GL, 2500);
  check(ex5 && Math.abs(ex5.x - (a.x - 25)) < 0.3 && Math.abs(ex5.z - (a.z + 4)) < 0.3, `벽 너머 목표 지점에 착탄 (${ex5 && ex5.x.toFixed(1)}, ${ex5 && ex5.z.toFixed(1)})`);
  console.log('== 포물선이 벽(7m)보다 낮게 지나면 벽에 맞는다 (유탄: 맞은 높이에서 폭발)');
  // (212, 380) → (200, 383.5): 거리 12.5m, 꼭대기 4.4m → x 204 벽에서 높이 약 4.6m < 5m
  a.send(new W(T.CS_RELOAD).u8(GL));
  await sleep(2700);
  a.drop(T.SC_EXPLOSION);
  lob(a, GL, a.x - 12, a.z + 3.5, ++a.shotSeq);
  const ex7 = await a.wait(T.SC_EXPLOSION, m => m.weapon === GL, 2500);
  check(ex7 && ex7.x >= 204.9 && ex7.x < 205.6 && ex7.y > 3.5 && ex7.y < 7, `유탄은 벽면에 맞은 높이에서 폭발 (x ${ex7 && ex7.x.toFixed(2)}, y ${ex7 && ex7.y}, 벽 x 201~204)`);
  console.log('== 목표가 벽 칸이면 사수 쪽으로 돌아와 벽 앞');
  a.send(new W(T.CS_RELOAD).u8(GL));
  await sleep(2700);
  a.drop(T.SC_EXPLOSION);
  lob(a, GL, a.x - 30, a.z, ++a.shotSeq);       // x 182 = 벽(177~182)
  const ex6 = await a.wait(T.SC_EXPLOSION, m => m.weapon === GL, 2500);
  check(ex6 && ex6.x >= 183 && ex6.x < 183.6, `벽 앞 착탄 (x ${ex6 && ex6.x.toFixed(2)})`);

  a.close(); b.close();
  console.log(failures() ? `FAIL ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})();
