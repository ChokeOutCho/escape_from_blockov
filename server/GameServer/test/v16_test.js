// [테스트 전용] v16 인벤토리·장비·방탄복·연막탄·사망 가방 (game-spec 29장) — test/v16 설정 (test/v15 + start_items "31:1,40:1,8:2", 포트 10519)
// 사용: node v16_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10519);
const SC_ITEM_DEFS = 3159, SC_EQUIP_DUR = 3160, SC_SMOKE = 3161, CS_ITEM_MOVE = 3034, SC_CONTENTS = 3120;
const EQ = e => 0x40 + e, INV_ANY = 0x3F, AUTO = 0xFF;

(async () => {
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && eb && eb.result === 0, '입장 (프로토콜 v16)');
  await sleep(400);
  const mv = (bot, x, z) => { bot.x = x; bot.z = z; bot.send(new W(T.CS_MOVE).f(x).f(z).f(0).f(0).f(0).u16(++bot.moveSeq).u32(bot.serverNow() >>> 0)); };
  const walk = async (bot, x, z) => { for (;;) { const dx = x - bot.x, dz = z - bot.z, d = Math.hypot(dx, dz); if (d < 0.01) break; const s = Math.min(1, d); mv(bot, bot.x + dx / d * s, bot.z + dz / d * s); await sleep(100); } };
  const itemMove = (bot, from, to, count = 0, cid = 0) => bot.send(new W(CS_ITEM_MOVE).u8(from).u8(to).u8(count).u32(cid));
  const lastInv = bot => bot.all.filter(m => m.type === T.SC_INVENTORY).pop();

  console.log('== 입장: 아이템 표·장비·인벤토리');
  const defs = a.all.find(m => m.type === SC_ITEM_DEFS);
  check(defs && defs.len === 3 + 8 * 11, `SC_ITEM_DEFS 11개 (len ${defs && defs.len})`);
  let inv = lastInv(a);
  check(inv && inv.capacity === 10, `칸 수 = 기본 6 + 가방1 4 → ${inv && inv.capacity}`);
  check(inv && inv.vest.id === 31 && inv.vest.dur === 150, `방탄복2 내구도 150 (${inv && JSON.stringify(inv.vest)})`);
  check(inv && inv.equip[2].id === 8 && inv.equip[2].count === 2, `투척 칸 = 연막탄 2 (${inv && JSON.stringify(inv.equip[2])})`);
  check(inv && inv.bandages === 2 && inv.inv.some(s => s.id === 7 && s.count === 2), `인벤토리: 붕대 2, 수류탄 2 (투척 칸에서 밀려남) ${inv && JSON.stringify(inv.inv)}`);
  check(inv && inv.equip[1].id === 1, '권총 칸 W2 = 권총');

  console.log('== 옮기기');
  const gSlot = inv.inv.find(s => s.id === 7).slot;
  a.drop(T.SC_INVENTORY);
  itemMove(a, gSlot, EQ(2));
  inv = await a.wait(T.SC_INVENTORY, () => true, 800);
  check(inv && inv.equip[2].id === 7 && inv.inv.some(s => s.slot === gSlot && s.id === 8 && s.count === 2), `수류탄 → 투척 칸 (연막탄과 자리 바꿈) ${inv && JSON.stringify(inv.inv)}`);
  itemMove(a, EQ(4), INV_ANY);
  inv = await a.wait(T.SC_INVENTORY, () => true, 800);
  check(inv && inv.capacity === 6 && inv.bag.id === 0 && inv.inv.some(s => s.id === 40), `가방 벗기 → 칸 6, 가방은 인벤토리로 ${inv && JSON.stringify(inv.inv)}`);
  const bagSlot = inv.inv.find(s => s.id === 40).slot;
  itemMove(a, bagSlot, AUTO);
  inv = await a.wait(T.SC_INVENTORY, () => true, 800);
  check(inv && inv.capacity === 10 && inv.bag.id === 40, '인벤토리의 가방 → 알아서 = 장착 (칸 10)');
  itemMove(a, 1, 31);   // 칸 밖
  inv = await a.wait(T.SC_INVENTORY, () => true, 800);
  check(inv && inv.capacity === 10, '칸 수 밖으로 옮기기 → 거부, 인벤토리 재동기화');
  itemMove(a, EQ(1), INV_ANY);
  inv = await a.wait(T.SC_INVENTORY, () => true, 800);
  check(inv && inv.equip[1].id === 1, '권총(W2)은 옮길 수 없음');
  // 연막탄을 다시 투척 칸으로
  itemMove(a, inv.inv.find(s => s.id === 8).slot, EQ(2));
  inv = await a.wait(T.SC_INVENTORY, () => true, 800);
  check(inv && inv.equip[2].id === 8, '연막탄 → 투척 칸');
  check(!a.all.find(m => m.type === T.SC_KICK), '킥 없음');

  console.log('== 연막탄');
  await walk(a, 217.5, 380); await walk(b, 220, 380); await sleep(300);
  b.drop(T.SC_LOB); a.drop(T.SC_INVENTORY);
  a.send(new W(T.CS_LOB).u32(++a.shotSeq).u8(8).f(a.x).f(a.z).f(a.x - 10).f(a.z).u32(a.serverNow() >>> 0));
  const lob = await b.wait(T.SC_LOB, m => m.weapon === 8, 800);
  check(lob !== null, 'SC_LOB 연막탄');
  inv = await a.wait(T.SC_INVENTORY, () => true, 800);
  check(inv && inv.equip[2].id === 8 && inv.equip[2].count === 1, `투척 칸 연막탄 2 → 1 (${inv && JSON.stringify(inv.equip[2])})`);
  const sm = await b.wait(SC_SMOKE, () => true, 2500);
  check(sm && sm.len === 24, `SC_SMOKE 24B (방 전체) ${sm && sm.len}`);
  check((await b.wait(T.SC_EXPLOSION, () => true, 200)) === null && (await b.wait(T.SC_DAMAGE, () => true, 100)) === null, '연막: 폭발·피해 없음');
  // 다 쓰면 칸이 비고, 인벤토리에 같은 종류가 없으면 비어 있음
  await sleep(900);
  a.drop(T.SC_INVENTORY);
  a.send(new W(T.CS_LOB).u32(++a.shotSeq).u8(8).f(a.x).f(a.z).f(a.x - 8).f(a.z).u32(a.serverNow() >>> 0));
  inv = await a.wait(T.SC_INVENTORY, () => true, 800);
  check(inv && inv.equip[2].id === 0, `마지막 연막탄 → 투척 칸 비움 (${inv && JSON.stringify(inv.equip[2])})`);
  a.drop(T.SC_INVENTORY); b.drop(T.SC_LOB);
  await sleep(900);
  a.send(new W(T.CS_LOB).u32(++a.shotSeq).u8(8).f(a.x).f(a.z).f(a.x - 8).f(a.z).u32(a.serverNow() >>> 0));
  check((await a.wait(T.SC_INVENTORY, () => true, 800)) !== null && (await b.wait(T.SC_LOB, m => m.weapon === 8, 300)) === null, '없는 연막탄 → 인벤토리 보정, SC_LOB 없음');

  console.log('== 방탄복 (피해 30% 감소, 내구도 = 감소 전 피해)');
  let hits = 0, reduced = 0, fullAfterBreak = false, durSeen = [];
  b.drop(T.SC_DAMAGE); a.drop(SC_EQUIP_DUR);
  for (let i = 0; i < 12 && a.alive; i++) {
    await sleep(320);
    const dx = a.x - b.x, dz = a.z - b.z, d = Math.hypot(dx, dz);
    const seq = ++b.shotSeq;
    b.send(new W(T.CS_FIRE).u32(seq).u8(1).f(b.x).f(b.z).f(dx / d).f(dz / d).u32(b.serverNow() - 40).u8(0).u8(0));
    await sleep(Math.ceil(d / 100 * 1000) + 40);
    b.send(new W(T.CS_HIT_REPORT).u8(1).u32(seq).u8(0).u32(ea.id).f(a.x - dx / d * 0.4).f(a.z - dz / d * 0.4));
    const dm = await b.wait(T.SC_DAMAGE, m => m.victim === ea.id && m.seq === seq, 500);
    const du = await a.wait(SC_EQUIP_DUR, () => true, 300);
    if (du) durSeen.push(du.len === 6 ? a.all.length : -1);
    if (dm) { hits++; if (dm.dmg === 14) reduced++; if (dm.dmg === 20 && reduced >= 7) fullAfterBreak = true; }
  }
  check(reduced >= 7, `피해 20 → 14 (${reduced}회)`);
  check(fullAfterBreak || !a.alive, '내구도 150 소진 뒤 피해 20 (또는 그 전에 쓰러짐)');
  check(durSeen.length >= 7, `SC_EQUIP_DUR 6B 수신 ${durSeen.length}회`);

  console.log('== 사망 가방: 가진 것 전부');
  const bag = await b.wait(T.SC_C_CREATE, () => true, 3000);
  check(bag && bag.list.length === 1 && bag.list[0].ctype === 1, `사망 가방 생성 ${bag && JSON.stringify(bag.list)}`);
  if (bag) {
    const id = bag.list[0].id;
    await sleep(1100);
    b.send(new W(T.CS_OPEN).u32(id));
    const c = await b.wait(SC_CONTENTS, m => m.id === id, 800);
    const ids = c ? c.items.map(s => s.id) : [];
    check(c && ids.includes(31) && ids.includes(40) && ids.includes(7) && ids.includes(20), `내용물: 방탄복·가방·수류탄·붕대 ${c && JSON.stringify(c.items)}`);
    const vi = c ? c.items.findIndex(s => s.id === 31) : 0;
    b.drop(T.SC_INVENTORY);
    itemMove(b, 0x80 + vi, AUTO, 0, id);
    const ib = await b.wait(T.SC_INVENTORY, () => true, 800);
    check(ib && ib.vest.dur === 150 && ib.inv.some(s => s.id === 31 && s.dur === 0), `가방의 다 닳은 방탄복 → B는 이미 입고 있어 인벤토리로 (내구도 0) ${ib && JSON.stringify(ib.inv)}`);
    const c2 = await b.wait(SC_CONTENTS, m => m.id === id, 800);
    check(c2 && !c2.items.some(s => s.id === 31), '열어 둔 B에게 내용 갱신 (방탄복 빠짐)');
    b.send(new W(T.CS_TAKE).u32(id).u8(4));
    const ib2 = await b.wait(T.SC_INVENTORY, () => true, 800);
    check(ib2 && ib2.bag.id === 40 && ib2.capacity === 10 && ib2.bandages >= 2, `[모두 갖기] → 가방 장착·붕대 ${ib2 && JSON.stringify(ib2.inv)}`);
    check((await b.wait(T.SC_C_DELETE, m => m.ids.includes(id), 800)) !== null, '비면 가방 제거');
  }
  const ra = await a.wait(T.SC_RESPAWN, () => true, 3000);
  await sleep(200);
  inv = lastInv(a);
  check(ra && inv && inv.vest.id === 31 && inv.vest.dur === 150 && inv.bandages === 2, `부활 → 시작 장비 다시 (${inv && JSON.stringify(inv.vest)})`);
  check(!a.all.find(m => m.type === T.SC_KICK) && !b.all.find(m => m.type === T.SC_KICK), '킥 없음');
  console.log(failures() ? `${failures()} FAILED` : 'ALL PASSED');
  process.exit(failures() ? 1 : 0);
})();
