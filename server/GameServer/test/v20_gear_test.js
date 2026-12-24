// [테스트 전용] v17 악세서리·보조장비·상태 이상·소모품 (game-spec 33장) — test/v20 진영전 방 (start_items로 물건을 갖고 시작), 포트 10523
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1', PORT = +(process.argv[3] || 10523);
const EQ = e => 0x40 + e, ACC = (e, k) => 0x60 + e * 4 + k, INV_ANY = 0x3f, AUTO = 0xff, GROUND = 0xfc;
const W1 = 0, PISTOL = 1, VEST = 3, BAG = 4, MAIN2 = 5, G1 = 6, G2 = 7;
(async () => {
  const a = new Bot('A', HOST, PORT), c = new Bot('C', HOST, PORT);
  let b = new Bot('B', HOST, PORT);
  await a.connect(); await a.enter('Alpha', 0); await b.connect(); await b.enter('Bravo', 1); await c.connect(); await c.enter('Charlie', 1);
  await sleep(300);
  const inv = x => x.all.filter(m => m.type === T.SC_INVENTORY).pop();
  const slotOf = (x, id) => { const s = inv(x).inv.find(s => s.id === id); return s ? s.slot : 0x3e; };
  const mv = async (x, from, to) => { x.send(new W(T.CS_ITEM_MOVE).u8(from).u8(to).u8(0).u32(0)); await sleep(110); return inv(x); };
  const equip = async (x, id, to = AUTO) => mv(x, slotOf(x, id), to);
  const sw = async (x, s) => { x.send(new W(T.CS_SWITCH).u8(s)); await sleep(120); };
  const shoot = async (x, y, wid, pellets = 1) => {
    const dx = y.x - x.x, dz = y.z - x.z, d = Math.hypot(dx, dz) || 0.01, ux = dx / d, uz = dz / d, seq = ++x.shotSeq;
    y.drop(T.SC_DAMAGE); y.drop(T.SC_STATUS);
    x.send(new W(T.CS_FIRE).u32(seq).u8(wid).f(x.x).f(x.z).f(ux).f(uz).u32(x.serverNow() - 60).u8(0).u8(0));
    await sleep(40);
    const h = new W(T.CS_HIT_REPORT).u8(pellets);
    for (let i = 0; i < pellets; i++) h.u32(seq).u8(i).u32(y.id).f(y.x - ux * 0.4).f(y.z - uz * 0.4);
    x.send(h); await sleep(110);
    return y.msgs.filter(m => m.type === T.SC_DAMAGE && m.victim === y.id && m.seq === seq).map(m => m.dmg);
  };
  const stat = x => x.all.filter(m => m.type === T.SC_STATUS).pop() || { burn: 0, sticky: 0, taser: 0 };

  console.log('== 장비 칸');
  let i = inv(a);
  check(i.equip.length === 8 && i.equip[W1].id === 5 && i.equip[MAIN2].id === 2 && i.equip[PISTOL].id === 1, `주무기 2칸 + 권총 (${i.equip.map(e => e.id)})`);
  i = await equip(a, 130); check(i.equip[W1].acc[0] === 130, '공격력 하 → 들고 있는 소총 1번째 칸');
  i = await equip(a, 132); check(i.equip[W1].acc[0] === 132 && i.inv.some(s => s.id === 130), '공격력 상 → 같은 효과라 바꿔 끼움 (중복 불가)');
  i = await mv(a, slotOf(a, 130), ACC(W1, 1)); check(!i.equip[W1].acc[1], '같은 효과를 두 번째 칸에 직접 끼우기 거부');
  i = await mv(a, slotOf(a, 143), ACC(W1, 1)); check(!i.equip[W1].acc[1], '산탄총 전용(집탄)을 소총에 거부');
  i = await mv(a, slotOf(a, 143), ACC(MAIN2, 0)); check(i.equip[MAIN2].acc[0] === 143, '집탄 → 산탄총');
  i = await mv(a, slotOf(a, 136), ACC(W1, 1)); check(i.equip[W1].acc[1] === 136, '소이탄 → 소총 2번째 칸');
  i = await mv(a, ACC(W1, 2), INV_ANY); check(i.equip[W1].acc[1] === 136, '없는 칸(3번째) 무시');

  console.log('== 피해·화상');
  await sw(a, 1); await sleep(300);
  let d = await shoot(a, b, 5); check(d[0] === 24, `소총 25 x 1.08 x 방탄복1(-10%) = ${d}`);
  check(stat(b).burn === 1, `화상 ${stat(b).burn}`);
  await sleep(200);
  for (let k = 0; k < 5; k++) { await shoot(a, b, 5); await sleep(60); }
  check(stat(b).burn >= 3 && stat(b).burn <= 5, `화상 중첩 ${stat(b).burn} (상한 5, 1초마다 -1)`);
  const hp0 = b.all.filter(m => m.type === T.SC_DAMAGE && m.victim === b.id).pop().hp;
  await sleep(6300);
  const tick = b.all.filter(m => m.type === T.SC_DAMAGE && m.victim === b.id && m.seq === 0);
  check(stat(b).burn === 0 && tick.length >= 3 && tick[tick.length - 1].dmg === 1, `화상이 스스로 꺼짐, 피해 ${tick.map(m => m.dmg)} (체력 ${hp0} → ${tick.length && tick[tick.length - 1].hp})`);
  i = await mv(a, ACC(W1, 0), INV_ANY); i = await mv(a, slotOf(a, 137), ACC(W1, 0)); check(i.equip[W1].acc[0] === 137, '기폭 장착');
  let boom = 0; for (let k = 0; k < 5; k++) { const x = await shoot(a, b, 5); if (x[0] > 23) boom = x[0]; await sleep(50); }
  check(boom === 31 || boom === 33, `화상 4 이상에서 기폭: 23 + 화상 x 2 = ${boom}`);
  b = c;      // 맞지 않은 세 번째 사람으로
  i = await mv(a, ACC(W1, 0), INV_ANY); i = await mv(a, slotOf(a, 140), ACC(W1, 0)); await shoot(a, b, 5);
  check(stat(b).sticky === 12 && stat(b).stickyMs > 300 && stat(b).stickyMs <= 500, `끈끈이 상 -${stat(b).sticky}% ${stat(b).stickyMs}ms`);

  console.log('== 산탄총·권총');
  await sleep(1500); await sw(a, 4); await sleep(200);
  d = await shoot(a, b, 2, 5); check(d.length === 5 && d.every(x => x === 28), `집탄 산탄총 34 x 0.9 x 방탄복 x 5발 = ${d}`);
  i = await mv(a, slotOf(a, 154), ACC(PISTOL, 0)); check(i.equip[PISTOL].acc[0] === 154, '테이저건 → 권총');
  await sw(a, 2); await sleep(200);
  const c0 = await shoot(a, b, 1); check(c0[0] === 20, `테이저건 54 x 0.4 x 방탄복 = ${c0}`);
  check(stat(b).taser === 50, `테이저 둔화 ${stat(b).taser}%`);
  const c1 = await shoot(a, b, 1); check(c1.length === 0, '쿨타임 +1초: 바로 다시 쏘면 버림');

  console.log('== 소모품');
  b.hpNow = () => { const m = b.all.filter(m => (m.type === T.SC_DAMAGE && m.victim === b.id) || (m.type === T.SC_HP && m.id === b.id)).pop(); return m.hp; };
  await sleep(1200);
  let h = b.hpNow(); b.send(new W(T.CS_BANDAGE)); await sleep(3300);
  check(b.hpNow() === Math.min(300, h + 75) && inv(b).bandages === 1, `물고기 3초 +75 (${h} → ${b.hpNow()})`);
  h = b.hpNow(); b.send(new W(T.CS_USE_ITEM).u8(22)); await sleep(1800); const h1 = b.hpNow(); await sleep(3000);
  check(h >= 300 || (b.hpNow() > h1 && b.hpNow() <= h1 + 24), `새우: 천천히 회복 (${h} → ${h1} → ${b.hpNow()})`);
  h = b.hpNow(); if (h < 300) { b.send(new W(T.CS_USE_ITEM).u8(21)); await sleep(6300); check(b.hpNow() === 300 && !inv(b).inv.some(s => s.id === 21), `오징어 6초 → ${b.hpNow()}`); }

  console.log('== 방탄복·가방·보조장비');
  i = await equip(b, 158); check(i.equip[VEST].acc[0] === 158, '중량 방탄판 → 방탄복');
  await sw(a, 1); await sleep(200); d = await shoot(a, b, 5); check(d[0] === 20, `방탄복1(-10%) x 중량판(-10%): 25 → ${d}`);
  i = await equip(b, 167); await sleep(150); i = inv(b);
  check(i.equip[BAG].acc[0] === 167 && !i.inv.some(s => s.id === 21 || s.id === 22), '물고기 수집가: 오징어·새우 떨어뜨림');
  i = await equip(a, 175); check(i.equip[G1].id === 175, '발 - 스프링 → 보조장비 1');
  i = await mv(a, slotOf(a, 176), EQ(G2)); check(i.equip[G2].id === 0, '같은 부위(발) 두 개 거부');
  i = await equip(a, 186); check(i.equip[G2].id === 186, '깃털 - 배치기 → 보조장비 2');
  b.drop(T.SC_ROLL); a.send(new W(T.CS_ROLL).f(a.x).f(a.z).f(1).f(0).u32(a.serverNow() >>> 0));
  let r = await b.wait(T.SC_ROLL, m => m.id === a.id, 800); const rd = r ? Math.hypot(r.ex - r.sx, r.ez - r.sz) : 0;
  check(r && (Math.abs(rd - 10.35) < 0.3 || rd < 9), `스프링 구르기 ${rd.toFixed(2)}m (9 x 1.15 = 10.35, 벽이면 짧음)`);
  if (r) { a.x = r.ex; a.z = r.ez; } await sleep(700);
  i = await mv(a, slotOf(a, 176), EQ(G1)); check(i.equip[G1].id === 176 && i.inv.some(s => s.id === 175), '오리발로 바꿔 낌');
  b.drop(T.SC_ROLL); a.send(new W(T.CS_ROLL).f(a.x).f(a.z).f(-1).f(0).u32(a.serverNow() >>> 0));
  check((await b.wait(T.SC_ROLL, m => m.id === a.id, 500)) === null, '오리발: 구르기 불가');

  console.log('== 총 버리고 줍기: 악세서리가 따라간다');
  i = await mv(a, EQ(W1), GROUND); const gm = a.all.filter(m => m.type === T.SC_GROUND_CREATE).pop(); const gi = gm && gm.list.find(x => x.item === 5);
  check(i.equip[W1].id === 0 && gi && gi.acc[0] === 140 && gi.acc[1] === 136, `바닥의 소총에 악세서리 (${gi && gi.acc})`);
  check(i.equipped === 4, '들고 있던 총을 버리면 다른 주무기를 든다');
  if (gi) { a.send(new W(T.CS_PICKUP).u32(gi.id)); await sleep(150); i = inv(a); check(i.equip[W1].id === 5 && i.equip[W1].acc[0] === 140, '다시 주우면 그대로'); }
  check(!a.all.some(m => m.type === T.SC_KICK) && !b.all.some(m => m.type === T.SC_KICK), '킥 없음');
  a.close(); b.close(); c.close();
  console.log(failures() ? `FAILURES: ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
