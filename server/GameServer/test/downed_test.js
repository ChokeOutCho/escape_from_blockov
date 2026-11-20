// [테스트 전용] v9 빈사·부활·스태미나 (game-spec 19.15, 19.17-3/4) — test/downed 설정 (빈사 100, 초당 20 감소 = 5초, 부활 1초, 부활 타이머 8초)
// 사용: node downed_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10510);
const bot = async (label, name, team) => { const b = new Bot(label, HOST, PORT); await b.connect(); b.me = await b.enter(name, team); return b; };

// shooter가 target을 빈사로 만든다 (권총 20 x 5)
async function down(shooter, target, watcher) {
  watcher.drop(T.SC_PLAYER_DOWN);
  for (let i = 0; i < 5; i++) {
    const s = shooter.fire(target.x, target.z);
    await sleep(Math.min(1500, s.dist / 100 * 1000) + 20);
    shooter.hit(s, target);
    await sleep(300);
    if (watcher.msgs.some(m => m.type === T.SC_PLAYER_DOWN && m.victim === target.id)) break;    // 빈사가 되면 그만 쏜다
  }
  return watcher.wait(T.SC_PLAYER_DOWN, m => m.victim === target.id, 1500);
}

(async () => {
  const a = await bot('A', 'Alpha', 0), c = await bot('C', 'Charlie', 0), b = await bot('B', 'Bravo', 1), e = await bot('E', 'Echo', 1);
  await a.walkTo(565, 420); await c.walkTo(566.2, 420); await b.walkTo(585, 420); await e.walkTo(585, 423);   // v11: 세로 480m 안
  await sleep(300);

  console.log('== 빈사 진입');
  const dn = await down(b, a, c);
  check(dn && dn.attacker === b.id && dn.downedHp === 100, `체력 0 → 즉시 사망이 아니라 빈사 SC_PLAYER_DOWN (빈사 체력 ${dn && dn.downedHp})`);
  check(dn && dn.len === 18 && dn.decay === 20 && dn.respawnAt > 0, `SC_PLAYER_DOWN 18B: 부활 시각 + 초당 감소 ${dn && dn.decay} (downed_decay_per_sec 20)`);
  check(a.all.every(m => m.type !== T.SC_DEATH_INFO), '빈사 중에는 SC_DEATH_INFO 없음');
  c.drop(T.SC_FIRE);
  a.fire(b.x, b.z);
  check((await c.wait(T.SC_FIRE, () => true, 400)) === null, '빈사 중 사격 → 무시');
  a.drop(T.SC_CORRECT);
  a.move(a.x - 0.2, a.z, -2, 0); await sleep(150); a.move(a.x - 0.2, a.z, -2, 0);
  check((await a.wait(T.SC_CORRECT, () => true, 300)) === null, '기어가기(2 m/s) 이동은 받음');
  a.move(a.x - 3, a.z, -12, 0);
  check((await a.wait(T.SC_CORRECT, () => true, 500)) !== null, '빈사 중 걷기 속도 이동 → 보정');
  a.x = a.last(T.SC_CORRECT).x; a.z = a.last(T.SC_CORRECT).z;

  console.log('== 아군 부활 (F 유지 1초 설정)');
  await c.walkTo(a.x + 1.2, a.z);
  c.send(new W(T.CS_REVIVE).u32(a.id).u8(1));
  const rb = await b.wait(T.SC_REVIVE, m => m.target === a.id && m.state === 1, 1000);
  check(rb && rb.reviver === c.id && rb.endMs > 0, '부활 시작 SC_REVIVE(1) 주변 방송 (상대 B도 봄)');
  const rd = await c.wait(T.SC_REVIVE, m => m.target === a.id && m.state === 2, 2000);
  const hp = await a.wait(T.SC_HP, m => m.id === a.id && m.hp === 30, 1000);
  check(rd && hp, '1초 뒤 부활 완료 SC_REVIVE(2), 체력 30');

  console.log('== 부활 취소 · 한 명만 · 빈사에서 사망');
  const dn2 = await down(b, a, c);
  check(dn2 !== null, '다시 빈사');
  c.send(new W(T.CS_REVIVE).u32(a.id).u8(1));
  await c.wait(T.SC_REVIVE, m => m.state === 1, 800);
  await c.walkTo(a.x + 4, a.z);
  const rc = await c.wait(T.SC_REVIVE, m => m.target === a.id && m.state === 0, 800);
  check(rc !== null, '살리던 사람이 2m 밖으로 → 취소 SC_REVIVE(0)');
  const downAt = dn2.at;
  const die = await a.wait(T.SC_DEATH_INFO, () => true, 6500);
  const dieAt = die ? die.at : 0;
  check(die && die.killer === b.id && dieAt - downAt >= 4500 && dieAt - downAt <= 5800, `빈사 체력 100 / 초당 20 → 약 5초 뒤 사망, 처치자 = 빈사로 만든 B (${dieAt - downAt}ms)`);
  check(die && die.respawnAt - a.serverNow() < 3600, `부활 타이머는 빈사 순간부터 (남은 ${die && die.respawnAt - a.serverNow()}ms ≈ 8초 - 빈사 5초)`);
  await a.wait(T.SC_RESPAWN, () => true, 5000);
  await a.walkTo(565, 420);
  await sleep(300);

  console.log('== 빈사 중 피격 → 사망 (처치 점수는 빈사로 만든 사람)');
  const dn3 = await down(b, a, c);
  check(dn3 !== null, '빈사');
  b.drop(T.SC_SCORE);
  const s = e.fire(a.x, a.z);
  await sleep(Math.min(1500, s.dist / 100 * 1000) + 20);
  e.hit(s, a);
  const dmg = await c.wait(T.SC_DAMAGE, m => m.victim === a.id && m.attacker === e.id, 800);
  check(dmg && dmg.hp < 100, `빈사 중 피격 → 빈사 체력 감소 (${dmg && dmg.hp})`);
  for (let i = 0; i < 5; i++) { const s2 = e.fire(a.x, a.z); await sleep(Math.min(1500, s2.dist / 100 * 1000) + 20); e.hit(s2, a); await sleep(300); }
  const die2 = await a.wait(T.SC_DEATH_INFO, () => true, 2000);
  const sc = await b.wait(T.SC_SCORE, m => m.kills >= 2, 1000);
  check(die2 && die2.killer === b.id && sc, `E가 마무리해도 처치자는 B (killer ${die2 && die2.killer}, B 처치 ${sc && sc.kills})`);
  await a.wait(T.SC_RESPAWN, () => true, 9000);

  console.log('== 스태미나 (구르기 30, 달리기 초당 20, 쿨타임 없음)');
  const r = await bot('R', 'Runner', 0);
  await r.walkTo(560, 435);
  const roll = (dx, dz) => r.send(new W(T.CS_ROLL).f(r.x).f(r.z).f(dx).f(dz).u32(0));
  r.drop(T.SC_CORRECT);
  // 걷기 3초 (스태미나 그대로)
  for (let i = 0; i < 30; i++) { r.move(r.x + 1.2, r.z, 12, 0); await sleep(100); }
  roll(0, 1);
  await sleep(350);
  check((await r.wait(T.SC_CORRECT, () => true, 300)) === null, '걷기만 했으면 구르기 가능 (100 → 70)');
  r.z += 9;
  r.move(r.x, r.z, 0, 0); await sleep(100);
  // 달리기 5초: 70 - 100 → 지침
  let corr = 0;
  for (let i = 0; i < 50; i++) { r.move(r.x + (i < 25 ? 1.4 : -1.4), r.z, i < 25 ? 14 : -14, 0); await sleep(100); }   // 달리기 14 m/s (sprint_multiplier 1.2)
  r.move(r.x, r.z, 0, 0);
  corr = r.msgs.filter(m => m.type === T.SC_CORRECT).length;
  console.log('   (달리기 중 보정', corr, ')');
  r.drop(T.SC_CORRECT);
  roll(0, -1);
  const rej = await r.wait(T.SC_CORRECT, () => true, 800);
  check(rej !== null, '달리기로 스태미나를 다 쓰면 구르기 거부 + 보정');
  if (rej) { r.x = rej.x; r.z = rej.z; }
  await sleep(2600);         // 0.8초 뒤 초당 25 회복 → 30 이상
  r.drop(T.SC_CORRECT);
  roll(0, -1);
  await sleep(350);
  check((await r.wait(T.SC_CORRECT, () => true, 300)) === null, '쉬면 회복 → 다시 구르기');
  [a, b, c, e, r].forEach(x => x.close());

  console.log(failures() ? `\n${failures()} FAILED` : '\nALL PASSED');
  process.exit(failures() ? 1 : 0);
})().catch(err => { console.error(err); process.exit(2); });
