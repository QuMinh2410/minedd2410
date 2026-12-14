/* ==========================================================================
   Gunny 4.1 Studio Admin — Client Controller (Vanilla JS, Zero Dependencies)
   Talks to /Admin/mainRequest.ashx/<Method> with Cookie Authentication
   ========================================================================== */
(function () {
  "use strict";

  const GAME_OPTIONS_META = [
    { key: "StrengthenAlwaysSucceed", title: "Cường hóa luôn thành công 100%", desc: "Mọi lần cường hóa vật phẩm đều lên cấp ngay lập tức." },
    { key: "ItemAdvanceAlwaysSucceed", title: "Tăng bậc bằng Đá tăng bậc luôn thành công", desc: "Bỏ tỉ lệ xịt khi nâng cấp trang bị lên bậc cao." },
    { key: "WishBeadAlwaysSucceed", title: "Dát vàng bằng Châu báu chúc phúc luôn thành công", desc: "Châu báu chúc phúc dát vàng trang bị tỉ lệ 100%." },
    { key: "CardResetAlwaysMax", title: "Tẩy điểm thẻ bài luôn ra chỉ số tối đa", desc: "Mỗi lần tẩy thẻ bài sẽ nhận ngay dòng chỉ số cao nhất." },
    { key: "TexpNoDailyLimit", title: "Tu luyện không giới hạn số lần mỗi ngày", desc: "Cho phép uống nước tu luyện liên tục không bị chặn trần ngày." },
    { key: "SkipCheckCode", title: "Tắt mã xác nhận chống Bot trong trận & két sắt", desc: "Không bao giờ hiện bảng chọn số captcha khi chơi." },
    { key: "BotMatchIgnoreAimTime", title: "Đấu với Bot không tính thời gian ngắm bắn vào Delay", desc: "Giúp người chơi không bị thiệt lượt so với Bot ngắm tức thì." },
    { key: "FreeMatchCountsAsGuildWar", title: "Đấu tự do (kể cả đấu 1 mình với Bot) tính là Chiến Hội", desc: "Dễ dàng hoàn thành nhiệm vụ Chiến Hội khi chơi Offline." }
  ];

  const state = {
    playerPage: 1,
    playerPageSize: 15,
    playerTotal: 0,
    playerFilter: "all",
    currentChar: null,
    currentBagFilter: "equipped",
    editingItem: null,
    catalogPage: 1,
    catalogPageSize: 18,
    catalogTotal: 0,
    mailItems: []
  };

  function $(id) { return document.getElementById(id); }

  function esc(val) {
    return String(val == null ? "" : val)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function fmt(num) {
    const n = Number(num) || 0;
    return n.toLocaleString("vi-VN");
  }

  function intVal(id, fallback) {
    const v = parseInt($(id).value, 10);
    return Number.isNaN(v) ? (fallback || 0) : v;
  }

  function toast(msg, ok) {
    const stack = $("toastStack");
    const el = document.createElement("div");
    el.className = "toast " + (ok === false ? "err" : "ok");
    el.textContent = msg;
    stack.appendChild(el);
    setTimeout(function () {
      if (el.parentNode) el.parentNode.removeChild(el);
    }, 3800);
  }

  async function api(method, payload) {
    const res = await fetch("/Admin/mainRequest.ashx/" + method, {
      method: "POST",
      headers: { "Content-Type": "application/json; charset=utf-8" },
      credentials: "same-origin",
      body: JSON.stringify(payload || {})
    });
    if (res.status === 401) {
      window.location.href = "/login";
      throw new Error("Phiên đăng nhập đã hết hạn.");
    }
    const json = await res.json();
    if (!res.ok) {
      throw new Error(json.Message || ("Lỗi máy chủ (" + res.status + ")"));
    }
    return json.d;
  }

  // --------------------------------------------------------------------------
  // Navigation
  // --------------------------------------------------------------------------
  function switchView(viewName) {
    document.querySelectorAll(".nav-btn[data-view]").forEach(function (b) {
      b.classList.toggle("active", b.dataset.view === viewName);
    });
    document.querySelectorAll(".view-pane").forEach(function (p) {
      p.classList.toggle("active", p.id === "view-" + viewName);
    });
    if (viewName === "mail" && $("catalogGrid").children.length === 0) {
      loadCatalog();
    } else if (viewName === "config") {
      loadGameOptions();
    } else if (viewName === "ops") {
      loadEdictums();
    }
  }

  // --------------------------------------------------------------------------
  // Dashboard & Character List
  // --------------------------------------------------------------------------
  async function loadDashboard() {
    try {
      const d = await api("GetDashboardSummary");
      $("kpiOnline").textContent = fmt(d.OnlineCharacters);
      $("kpiCharacters").textContent = fmt(d.TotalCharacters);
      $("kpiAccounts").textContent = fmt(d.TotalAccounts);
      $("kpiBanned").textContent = fmt(d.BannedCharacters);
      const dot = $("centerStatusDot");
      dot.className = "dot " + (d.CenterOnline ? "online" : "offline");
      $("centerStatusText").textContent = d.CenterOnline
        ? "Center Server: Đang hoạt động"
        : "Center Server: Offline";
    } catch (e) {
      toast(e.message, false);
    }
  }

  async function loadPlayers() {
    const tbody = $("playersTableBody");
    try {
      const d = await api("SearchPlayers", {
        Query: $("playerSearchInput").value,
        Filter: state.playerFilter,
        Page: state.playerPage,
        PageSize: state.playerPageSize
      });
      state.playerTotal = d.Total;
      const maxPage = Math.max(1, Math.ceil(d.Total / state.playerPageSize));
      $("playerCountInfo").textContent = "Tổng cộng " + fmt(d.Total) + " nhân vật";
      $("playersPageLabel").textContent = "Trang " + d.Page + " / " + maxPage;
      $("btnPrevPlayers").disabled = d.Page <= 1;
      $("btnNextPlayers").disabled = d.Page >= maxPage;

      if (!d.Items || d.Items.length === 0) {
        tbody.innerHTML = '<tr><td colspan="9" class="empty-state">Không tìm thấy nhân vật phù hợp.</td></tr>';
        return;
      }

      tbody.innerHTML = d.Items.map(function (p) {
        const statusHtml = p.IsBanned
          ? '<span class="badge badge-danger">Đang khóa</span>'
          : (p.Online ? '<span class="badge badge-online">Online</span>' : '<span class="badge badge-offline">Offline</span>');
        const vipHtml = p.VIPLevel > 0 ? ' <span class="badge badge-gold">VIP ' + p.VIPLevel + '</span>' : '';
        return '<tr class="clickable-row" data-uid="' + p.UserID + '">'
          + '<td>#' + p.UserID + '</td>'
          + '<td><div style="font-weight:600;">' + esc(p.NickName) + vipHtml + '</div>'
          + '<div style="font-size:12px; color:var(--text-muted);">TK: ' + esc(p.UserName) + ' &middot; ' + (p.Sex ? "Nam" : "Nữ") + '</div></td>'
          + '<td>' + statusHtml + '</td>'
          + '<td class="num-right"><strong>' + p.Grade + '</strong></td>'
          + '<td class="num-right" style="color:var(--accent); font-weight:600;">' + fmt(p.FightPower) + '</td>'
          + '<td class="num-right" style="font-size:12.5px; color:var(--text-secondary);">'
          + fmt(p.Attack) + ' / ' + fmt(p.Defence) + ' / ' + fmt(p.Agility) + ' / ' + fmt(p.Luck) + '</td>'
          + '<td class="num-right">' + fmt(p.Money) + '</td>'
          + '<td class="num-right" style="font-size:12.5px;">' + fmt(p.Gold) + ' V<br/><span style="color:var(--text-muted);">' + fmt(p.GiftToken) + ' LK</span></td>'
          + '<td class="num-right"><button type="button" class="btn btn-sm">Chỉnh sửa</button></td>'
          + '</tr>';
      }).join("");

      tbody.querySelectorAll("tr[data-uid]").forEach(function (tr) {
        tr.addEventListener("click", function () {
          openCharacter(parseInt(tr.dataset.uid, 10));
        });
      });
    } catch (e) {
      tbody.innerHTML = '<tr><td colspan="9" class="empty-state">' + esc(e.message) + '</td></tr>';
    }
  }

  // --------------------------------------------------------------------------
  // Character Detail Inspector & Editor
  // --------------------------------------------------------------------------
  function describeTotem(step) {
    const s = Math.max(0, Math.min(350, Number(step) || 0));
    if (s === 0) return "Chưa mở Vật tổ";
    const page = Math.floor((s - 1) / 70) + 1;
    const rem = (s - 1) % 70;
    const star = Math.floor(rem / 14) + 1;
    return "Tầng " + page + " · " + star + " Sao (ID " + (10000 + s) + ")";
  }

  async function openCharacter(userId) {
    try {
      const d = await api("GetPlayerDetail", { UserID: userId });
      if (!d.Found) {
        toast(d.Message || "Không tìm thấy nhân vật.", false);
        return;
      }
      state.currentChar = d;
      $("charListPanel").style.display = "none";
      $("charEditorSection").style.display = "block";
      populateCharacterEditor(d);
    } catch (e) {
      toast(e.message, false);
    }
  }

  function populateCharacterEditor(d) {
    const c = d.Character;
    const b = d.CustomBuff;
    const e = d.EatPets;

    $("edHeroNick").textContent = c.NickName || "(Chưa đặt tên)";
    $("edHeroId").textContent = c.UserID;
    $("edHeroUser").textContent = c.UserName;
    $("edHeroLastDate").textContent = c.LastDate || "—";
    $("edHeroPass2").textContent = c.HasPasswordTwo ? "Đang bật" : "Không có";

    const stBadge = $("edHeroStatusBadge");
    if (c.IsBanned) {
      stBadge.className = "badge badge-danger";
      stBadge.textContent = "Đang khóa (" + c.ForbidDate + ")";
    } else if (c.Online) {
      stBadge.className = "badge badge-online";
      stBadge.textContent = "Đang Online (Live Sync)";
    } else {
      stBadge.className = "badge badge-offline";
      stBadge.textContent = "Offline";
    }

    const vipBadge = $("edHeroVipBadge");
    if (c.VIPLevel > 0) {
      vipBadge.style.display = "inline-flex";
      vipBadge.textContent = "VIP " + c.VIPLevel;
    } else {
      vipBadge.style.display = "none";
    }

    $("btnToggleBanChar").textContent = c.IsBanned ? "Mở khóa TK" : "Khóa tài khoản";
    $("btnKickChar").disabled = !c.Online;

    $("edPillPower").textContent = fmt(c.FightPower);
    $("edPillAtt").textContent = fmt(c.Attack);
    $("edPillDef").textContent = fmt(c.Defence);
    $("edPillAgi").textContent = fmt(c.Agility);
    $("edPillLuk").textContent = fmt(c.Luck);
    $("edPillHp").textContent = fmt(c.HP);

    // Custom Buff
    $("edBonusAtt").value = b.Attack;
    $("edBonusDef").value = b.Defence;
    $("edBonusAgi").value = b.Agility;
    $("edBonusLuk").value = b.Luck;
    $("edBonusHp").value = b.HP;
    $("edBonusGuard").value = b.Guard;

    // Texp
    $("edTexpAtt").value = c.AttTexpExp;
    $("edTexpDef").value = c.DefTexpExp;
    $("edTexpSpd").value = c.SpdTexpExp;
    $("edTexpLuk").value = c.LukTexpExp;
    $("edTexpHp").value = c.HpTexpExp;
    $("edTexpCount").value = c.TexpCount;

    // Totem, Evo, Moe
    $("edTotemStep").value = c.TotemStep;
    $("edTotemHint").textContent = describeTotem(c.TotemStep);
    $("edEvoGrade").value = c.EvolutionGrade;
    $("edNecklaceExp").value = c.NecklaceExp;
    $("edMoeWeapon").value = e.WeaponLevel;
    $("edMoeHat").value = e.HatLevel;
    $("edMoeClothes").value = e.ClothesLevel;

    // Basic & Currencies & VIP
    $("edNickName").value = c.NickName;
    $("edSex").value = c.Sex ? "true" : "false";
    $("edHonor").value = c.Honor;
    $("edGrade").value = c.Grade;
    $("edGp").value = c.GP;
    $("edAutoSyncGp").checked = false;
    $("edWin").value = c.Win;
    $("edTotal").value = c.Total;
    $("edEscape").value = c.Escape;

    $("edVipLevel").value = c.VIPLevel;
    $("edVipType").value = String(c.TypeVIP);
    $("edVipExp").value = c.VIPExp;
    $("edVipExpire").value = c.VIPExpireDay;

    $("edMoney").value = c.Money;
    $("edMoneyLock").value = c.MoneyLock;
    $("edGold").value = c.Gold;
    $("edGiftToken").value = c.GiftToken;
    $("edMyHonor").value = c.MyHonor;
    $("edOffer").value = c.Offer;
    $("edScore").value = c.Score;
    $("edPetScore").value = c.PetScore;
    $("edDamageScores").value = c.DamageScores;
    $("edHardCurrency").value = c.HardCurrency;
    $("edAchievement").value = c.AchievementPoint;

    $("edItemCount").textContent = d.Items.length;
    $("edPetCount").textContent = d.Pets.length;

    renderCharacterItems();
    renderCharacterPets();
  }

  async function saveCharacterStats() {
    if (!state.currentChar) return;
    const uid = state.currentChar.Character.UserID;
    try {
      const res = await api("SavePlayerStats", {
        UserID: uid,
        NickName: $("edNickName").value,
        Sex: $("edSex").value === "true",
        Grade: intVal("edGrade", 1),
        GP: intVal("edGp", 0),
        AutoSyncGP: $("edAutoSyncGp").checked,
        Money: intVal("edMoney", 0),
        MoneyLock: intVal("edMoneyLock", 0),
        Gold: intVal("edGold", 0),
        GiftToken: intVal("edGiftToken", 0),
        Offer: intVal("edOffer", 0),
        MyHonor: intVal("edMyHonor", 0),
        Score: intVal("edScore", 0),
        PetScore: intVal("edPetScore", 0),
        DamageScores: intVal("edDamageScores", 0),
        HardCurrency: intVal("edHardCurrency", 0),
        AchievementPoint: intVal("edAchievement", 0),
        Honor: $("edHonor").value,
        TotemStep: intVal("edTotemStep", 0),
        EvolutionGrade: intVal("edEvoGrade", 0),
        NecklaceExp: intVal("edNecklaceExp", 0),
        TypeVIP: intVal("edVipType", 0),
        VIPLevel: intVal("edVipLevel", 0),
        VIPExp: intVal("edVipExp", 0),
        VIPExpireDay: $("edVipExpire").value,
        AttTexpExp: intVal("edTexpAtt", 0),
        DefTexpExp: intVal("edTexpDef", 0),
        SpdTexpExp: intVal("edTexpSpd", 0),
        LukTexpExp: intVal("edTexpLuk", 0),
        HpTexpExp: intVal("edTexpHp", 0),
        TexpCount: intVal("edTexpCount", 0),
        WeaponMoeLevel: intVal("edMoeWeapon", 0),
        HatMoeLevel: intVal("edMoeHat", 0),
        ClothesMoeLevel: intVal("edMoeClothes", 0),
        BonusAttack: intVal("edBonusAtt", 0),
        BonusDefence: intVal("edBonusDef", 0),
        BonusAgility: intVal("edBonusAgi", 0),
        BonusLuck: intVal("edBonusLuk", 0),
        BonusHP: intVal("edBonusHp", 0),
        BonusGuard: intVal("edBonusGuard", 0)
      });
      toast(res.Message, res.Saved);
      if (res.Saved) {
        await openCharacter(uid);
        loadDashboard();
      }
    } catch (e) {
      toast(e.message, false);
    }
  }

  // --------------------------------------------------------------------------
  // Character Items & Modal
  // --------------------------------------------------------------------------
  function renderCharacterItems() {
    const grid = $("charItemsGrid");
    if (!state.currentChar) return;
    const f = state.currentBagFilter;
    const filtered = state.currentChar.Items.filter(function (it) {
      if (f === "equipped") return it.IsEquipped;
      if (f === "0") return it.BagType === 0 && !it.IsEquipped;
      if (f === "1") return it.BagType === 1;
      return it.BagType !== 0 && it.BagType !== 1;
    });

    if (filtered.length === 0) {
      grid.innerHTML = '<div class="empty-state" style="grid-column:1/-1;">Không có vật phẩm nào trong ngăn này.</div>';
      return;
    }

    grid.innerHTML = filtered.map(function (it) {
      const strBadge = it.StrengthenLevel > 0 ? '<span class="item-str-tag">+' + it.StrengthenLevel + '</span>' : '';
      const cntBadge = it.Count > 1 ? '<span class="item-count-tag">x' + it.Count + '</span>' : '';
      const goldBadge = it.IsGold ? ' <span class="badge badge-gold" style="padding:0 5px; font-size:10px;">GOLD</span>' : '';
      const compText = (it.AttackCompose || it.DefendCompose || it.AgilityCompose || it.LuckCompose)
        ? ('HT: ' + it.AttackCompose + '/' + it.DefendCompose + '/' + it.AgilityCompose + '/' + it.LuckCompose)
        : (it.ValidDate === 0 ? 'Vĩnh viễn' : (it.ValidDate + ' ngày'));
      return '<div class="item-card' + (it.IsGold ? ' is-gold' : '') + '" data-itemid="' + it.ItemID + '">'
        + '<div class="item-thumb"><img src="' + esc(it.Icon) + '" alt="" onerror="this.onerror=null;this.src=\'/Images/7road.png\';" />'
        + strBadge + cntBadge + '</div>'
        + '<div class="item-info">'
        + '<div class="item-name" title="' + esc(it.Name) + '">' + esc(it.Name) + goldBadge + '</div>'
        + '<div class="item-sub">' + esc(it.SlotLabel) + ' &middot; #' + it.TemplateID + '</div>'
        + '<div class="item-compose">' + esc(compText) + (it.IsBinds ? ' · Khóa' : ' · Mở') + '</div>'
        + '</div></div>';
    }).join("");

    grid.querySelectorAll(".item-card[data-itemid]").forEach(function (card) {
      card.addEventListener("click", function () {
        const id = parseInt(card.dataset.itemid, 10);
        const found = state.currentChar.Items.find(function (x) { return x.ItemID === id; });
        if (found) openItemModal(found);
      });
    });
  }

  function openItemModal(item) {
    state.editingItem = item;
    $("modItemIcon").src = item.Icon || "/Images/7road.png";
    $("modItemName").textContent = item.Name;
    $("modItemMeta").textContent = item.SlotLabel + " · Template #" + item.TemplateID + " · ItemID " + item.ItemID;
    $("modItemStr").value = item.StrengthenLevel;
    $("modItemCount").value = item.Count;
    $("modItemValid").value = item.ValidDate;
    $("modItemAtt").value = item.AttackCompose;
    $("modItemDef").value = item.DefendCompose;
    $("modItemAgi").value = item.AgilityCompose;
    $("modItemLuk").value = item.LuckCompose;
    $("modItemGold").checked = !!item.IsGold;
    $("modItemBind").checked = !!item.IsBinds;
    $("itemEditModal").classList.add("open");
  }

  // --------------------------------------------------------------------------
  // Character Pets
  // --------------------------------------------------------------------------
  function renderCharacterPets() {
    const box = $("charPetsContainer");
    if (!state.currentChar || state.currentChar.Pets.length === 0) {
      box.innerHTML = '<div class="panel empty-state">Nhân vật này chưa sở hữu thú cưng nào.</div>';
      return;
    }

    box.innerHTML = state.currentChar.Pets.map(function (p) {
      const eq = p.IsEquip ? '<span class="badge badge-online">Đang xuất chiến</span>' : '<span class="badge badge-offline">Ô ' + p.Place + '</span>';
      return '<div class="panel" data-petid="' + p.ID + '">'
        + '<div class="panel-head">'
        + '<div style="display:flex;align-items:center;gap:10px;"><h3 class="panel-title">' + esc(p.Name) + '</h3>' + eq
        + '<span style="color:var(--text-muted);font-size:12px;">Template #' + p.TemplateID + ' · PetID ' + p.ID + '</span></div>'
        + '<div class="toolbar">'
        + '<button type="button" class="btn btn-sm pet-max-lv">Điền Cấp 70 &amp; No 10000</button>'
        + '<button type="button" class="btn btn-primary btn-sm pet-save-btn">Lưu Thú cưng</button>'
        + '</div></div>'
        + '<div class="fields-grid">'
        + '<div><label class="field-label">Tên thú cưng</label><input type="text" class="input p-name" value="' + esc(p.Name) + '" /></div>'
        + '<div><label class="field-label">Cấp (1 – 70)</label><input type="number" class="input input-num p-lv" value="' + p.Level + '" min="1" max="70" /></div>'
        + '<div><label class="field-label">Sao (1 – 5)</label><input type="number" class="input input-num p-star" value="' + p.Star + '" min="1" max="5" /></div>'
        + '<div><label class="field-label">Độ no (0 – 10000)</label><input type="number" class="input input-num p-hunger" value="' + p.Hunger + '" min="0" max="10000" /></div>'
        + '<div><label class="field-label">Tấn công</label><input type="number" class="input input-num p-att" value="' + p.Attack + '" min="0" /></div>'
        + '<div><label class="field-label">Phòng thủ</label><input type="number" class="input input-num p-def" value="' + p.Defence + '" min="0" /></div>'
        + '<div><label class="field-label">Nhanh nhẹn</label><input type="number" class="input input-num p-agi" value="' + p.Agility + '" min="0" /></div>'
        + '<div><label class="field-label">May mắn</label><input type="number" class="input input-num p-luk" value="' + p.Luck + '" min="0" /></div>'
        + '<div><label class="field-label">Máu (Blood)</label><input type="number" class="input input-num p-hp" value="' + p.Blood + '" min="0" /></div>'
        + '<div><label class="field-label">Tăng trưởng Công</label><input type="number" class="input input-num p-attg" value="' + p.AttackGrow + '" min="0" /></div>'
        + '<div><label class="field-label">Tăng trưởng Thủ</label><input type="number" class="input input-num p-defg" value="' + p.DefenceGrow + '" min="0" /></div>'
        + '<div><label class="field-label">Tăng trưởng Nhanh</label><input type="number" class="input input-num p-agig" value="' + p.AgilityGrow + '" min="0" /></div>'
        + '<div><label class="field-label">Tăng trưởng May</label><input type="number" class="input input-num p-lukg" value="' + p.LuckGrow + '" min="0" /></div>'
        + '<div><label class="field-label">Tăng trưởng Máu</label><input type="number" class="input input-num p-hpg" value="' + p.BloodGrow + '" min="0" /></div>'
        + '</div></div>';
    }).join("");

    box.querySelectorAll(".panel[data-petid]").forEach(function (card) {
      const pid = parseInt(card.dataset.petid, 10);
      card.querySelector(".pet-max-lv").addEventListener("click", function () {
        card.querySelector(".p-lv").value = 70;
        card.querySelector(".p-star").value = 5;
        card.querySelector(".p-hunger").value = 10000;
      });
      card.querySelector(".pet-save-btn").addEventListener("click", async function () {
        try {
          const uid = state.currentChar.Character.UserID;
          const res = await api("SavePlayerPet", {
            UserID: uid,
            PetID: pid,
            Name: card.querySelector(".p-name").value,
            Level: parseInt(card.querySelector(".p-lv").value, 10) || 1,
            Star: parseInt(card.querySelector(".p-star").value, 10) || 3,
            Hunger: parseInt(card.querySelector(".p-hunger").value, 10) || 10000,
            Attack: parseInt(card.querySelector(".p-att").value, 10) || 0,
            Defence: parseInt(card.querySelector(".p-def").value, 10) || 0,
            Agility: parseInt(card.querySelector(".p-agi").value, 10) || 0,
            Luck: parseInt(card.querySelector(".p-luk").value, 10) || 0,
            Blood: parseInt(card.querySelector(".p-hp").value, 10) || 0,
            AttackGrow: parseInt(card.querySelector(".p-attg").value, 10) || 0,
            DefenceGrow: parseInt(card.querySelector(".p-defg").value, 10) || 0,
            AgilityGrow: parseInt(card.querySelector(".p-agig").value, 10) || 0,
            LuckGrow: parseInt(card.querySelector(".p-lukg").value, 10) || 0,
            BloodGrow: parseInt(card.querySelector(".p-hpg").value, 10) || 0
          });
          toast(res.Message, res.Saved);
          if (res.Saved) await openCharacter(uid);
        } catch (e) {
          toast(e.message, false);
        }
      });
    });
  }

  // --------------------------------------------------------------------------
  // Send Mail & Item Catalog
  // --------------------------------------------------------------------------
  async function loadCatalog() {
    const grid = $("catalogGrid");
    try {
      const d = await api("SearchItemCatalog", {
        Query: $("catalogSearchInput").value,
        CategoryID: parseInt($("catalogCategorySelect").value, 10) || 0,
        Page: state.catalogPage,
        PageSize: state.catalogPageSize
      });
      state.catalogTotal = d.Total;
      const maxPage = Math.max(1, Math.ceil(d.Total / state.catalogPageSize));
      $("catalogTotalLabel").textContent = fmt(d.Total) + " vật phẩm";
      $("catalogPageLabel").textContent = "Trang " + d.Page + " / " + maxPage;
      $("btnPrevCatalog").disabled = d.Page <= 1;
      $("btnNextCatalog").disabled = d.Page >= maxPage;

      if (!d.Items || d.Items.length === 0) {
        grid.innerHTML = '<div class="empty-state" style="grid-column:1/-1;">Không tìm thấy vật phẩm nào.</div>';
        return;
      }

      grid.innerHTML = d.Items.map(function (it) {
        const stats = (it.Attack || it.Defence || it.Agility || it.Luck)
          ? ('C:' + it.Attack + ' T:' + it.Defence + ' N:' + it.Agility + ' M:' + it.Luck)
          : ('Tối đa x' + it.MaxCount);
        return '<div class="item-card" data-tpl="' + it.TemplateID + '">'
          + '<div class="item-thumb"><img src="' + esc(it.Icon) + '" alt="" onerror="this.onerror=null;this.src=\'/Images/7road.png\';" /></div>'
          + '<div class="item-info">'
          + '<div class="item-name" title="' + esc(it.Name) + '">' + esc(it.Name) + '</div>'
          + '<div class="item-sub">#' + it.TemplateID + ' &middot; Cat ' + it.CategoryID + '</div>'
          + '<div class="item-compose">' + esc(stats) + '</div>'
          + '</div></div>';
      }).join("");

      grid.querySelectorAll(".item-card[data-tpl]").forEach(function (card) {
        card.addEventListener("click", function () {
          const tplId = parseInt(card.dataset.tpl, 10);
          const item = d.Items.find(function (x) { return x.TemplateID === tplId; });
          if (item) attachMailItem(item);
        });
      });
    } catch (e) {
      toast(e.message, false);
    }
  }

  function attachMailItem(tpl) {
    const defComp = tpl.CanCompose ? 50 : 0;
    const defStr = tpl.CanStrengthen ? 15 : 0;
    state.mailItems.push({
      TemplateID: tpl.TemplateID,
      Name: tpl.Name,
      Icon: tpl.Icon,
      Count: 1,
      ValidDays: 0,
      Strengthen: defStr,
      Attack: defComp,
      Defend: defComp,
      Agility: defComp,
      Luck: defComp,
      IsBind: true,
      IsGold: false
    });
    renderMailAttachments();
    toast("Đã thêm '" + tpl.Name + "' vào thư.");
  }

  function renderMailAttachments() {
    $("mailItemCount").textContent = state.mailItems.length;
    const box = $("mailAttachedList");
    if (state.mailItems.length === 0) {
      box.innerHTML = '<div class="empty-state" style="padding:18px;">Bấm vào vật phẩm ở bảng bên phải để đính kèm vào thư.</div>';
      return;
    }

    box.innerHTML = state.mailItems.map(function (it, idx) {
      return '<div class="attached-item" data-idx="' + idx + '">'
        + '<div class="attached-top">'
        + '<div style="display:flex;align-items:center;gap:8px;min-width:0;">'
        + '<img src="' + esc(it.Icon) + '" alt="" style="width:32px;height:32px;object-fit:contain;" onerror="this.onerror=null;this.src=\'/Images/7road.png\';" />'
        + '<div style="min-width:0;"><div style="font-weight:600;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">' + esc(it.Name) + '</div>'
        + '<div style="font-size:11px;color:var(--text-muted);">#' + it.TemplateID + '</div></div></div>'
        + '<button type="button" class="btn btn-sm btn-danger m-remove">Xóa</button></div>'
        + '<div class="attached-mini-grid">'
        + '<div><label class="field-label">SL</label><input type="number" class="input m-cnt" value="' + it.Count + '" min="1" /></div>'
        + '<div><label class="field-label">Cường hóa</label><input type="number" class="input m-str" value="' + it.Strengthen + '" min="0" max="15" /></div>'
        + '<div><label class="field-label">Hạn (0=VV)</label><input type="number" class="input m-val" value="' + it.ValidDays + '" min="0" /></div>'
        + '<div><label class="field-label">HT Công</label><input type="number" class="input m-att" value="' + it.Attack + '" min="0" /></div>'
        + '<div><label class="field-label">HT Thủ</label><input type="number" class="input m-def" value="' + it.Defend + '" min="0" /></div>'
        + '<div><label class="field-label">HT Nhanh</label><input type="number" class="input m-agi" value="' + it.Agility + '" min="0" /></div>'
        + '<div><label class="field-label">HT May</label><input type="number" class="input m-luk" value="' + it.Luck + '" min="0" /></div>'
        + '<div style="grid-column:span 2;display:flex;align-items:end;gap:12px;padding-bottom:4px;">'
        + '<label class="check-inline"><input type="checkbox" class="m-gold"' + (it.IsGold ? ' checked' : '') + ' /> Dát vàng</label>'
        + '<label class="check-inline"><input type="checkbox" class="m-bind"' + (it.IsBind ? ' checked' : '') + ' /> Khóa</label>'
        + '</div></div></div>';
    }).join("");

    box.querySelectorAll(".attached-item[data-idx]").forEach(function (row) {
      const idx = parseInt(row.dataset.idx, 10);
      const item = state.mailItems[idx];
      function bindNum(sel, prop) {
        row.querySelector(sel).addEventListener("input", function (ev) {
          item[prop] = parseInt(ev.target.value, 10) || 0;
        });
      }
      bindNum(".m-cnt", "Count");
      bindNum(".m-str", "Strengthen");
      bindNum(".m-val", "ValidDays");
      bindNum(".m-att", "Attack");
      bindNum(".m-def", "Defend");
      bindNum(".m-agi", "Agility");
      bindNum(".m-luk", "Luck");
      row.querySelector(".m-gold").addEventListener("change", function (ev) { item.IsGold = ev.target.checked; });
      row.querySelector(".m-bind").addEventListener("change", function (ev) { item.IsBind = ev.target.checked; });
      row.querySelector(".m-remove").addEventListener("click", function () {
        state.mailItems.splice(idx, 1);
        renderMailAttachments();
      });
    });
  }

  // --------------------------------------------------------------------------
  // Gameplay Options & Notices
  // --------------------------------------------------------------------------
  async function loadGameOptions() {
    const list = $("gameOptionsList");
    try {
      const opts = await api("GetGameOptions");
      list.innerHTML = GAME_OPTIONS_META.map(function (m) {
        const checked = opts[m.key] ? " checked" : "";
        return '<div class="option-row">'
          + '<div><div class="option-title">' + esc(m.title) + '</div>'
          + '<div style="font-size:12.5px;color:var(--text-secondary);">' + esc(m.desc) + '</div>'
          + '<div class="option-key">' + esc(m.key) + '</div></div>'
          + '<label class="switch"><input type="checkbox" data-opt="' + esc(m.key) + '"' + checked + ' /><span class="slider"></span></label>'
          + '</div>';
      }).join("");

      list.querySelectorAll("input[data-opt]").forEach(function (chk) {
        chk.addEventListener("change", async function () {
          const name = chk.dataset.opt;
          const val = chk.checked;
          chk.disabled = true;
          try {
            const res = await api("SetGameOption", { Name: name, Value: val });
            if (!res.Saved) {
              chk.checked = !val;
              toast("Lưu cấu hình thất bại!", false);
            } else {
              toast(res.Reloaded ? ("Đã bật/tắt " + name + " trên máy chủ!") : ("Đã lưu " + name + " (áp dụng ở lần chạy tới)."));
            }
          } catch (e) {
            chk.checked = !val;
            toast(e.message, false);
          } finally {
            chk.disabled = false;
          }
        });
      });
    } catch (e) {
      toast(e.message, false);
    }
  }

  function isoDate(offsetYears) {
    const d = new Date();
    d.setFullYear(d.getFullYear() + (offsetYears || 0));
    return d.toISOString().substring(0, 10);
  }

  async function loadEdictums() {
    const box = $("edictumsContainer");
    try {
      const list = await api("GetEdictums");
      box.innerHTML = "";
      if (!list || list.length === 0) {
        box.innerHTML = '<div class="empty-state">Chưa có thông báo đăng nhập nào.</div>';
        return;
      }
      list.forEach(function (n) { appendEdictumCard(n); });
    } catch (e) {
      toast(e.message, false);
    }
  }

  function appendEdictumCard(n) {
    const box = $("edictumsContainer");
    const empty = box.querySelector(".empty-state");
    if (empty) empty.remove();

    const card = document.createElement("div");
    card.className = "panel";
    card.style.background = "var(--bg-elevated)";
    card.innerHTML = '<div class="panel-head">'
      + '<span class="badge badge-info">' + (n.ID ? ("ID #" + n.ID) : "Thông báo mới") + '</span>'
      + '<div class="toolbar">'
      + '<button type="button" class="btn btn-primary btn-sm ed-save">Lưu thông báo</button>'
      + '<button type="button" class="btn btn-danger btn-sm ed-del">Xóa</button>'
      + '</div></div>'
      + '<div class="fields-grid-3" style="margin-bottom:10px;">'
      + '<div style="grid-column:span 1;"><label class="field-label">Tiêu đề</label><input type="text" class="input ed-title" value="' + esc(n.Title) + '" /></div>'
      + '<div><label class="field-label">Ngày bắt đầu</label><input type="date" class="input ed-begin" value="' + esc(n.BeginDate) + '" /></div>'
      + '<div><label class="field-label">Ngày kết thúc</label><input type="date" class="input ed-end" value="' + esc(n.EndDate) + '" /></div>'
      + '</div>'
      + '<div><label class="field-label">Nội dung thông báo</label><textarea class="textarea ed-text">' + esc(n.Text) + '</textarea></div>';

    card.querySelector(".ed-save").addEventListener("click", async function () {
      try {
        const res = await api("SaveEdictum", {
          ID: n.ID || 0,
          Title: card.querySelector(".ed-title").value,
          Text: card.querySelector(".ed-text").value,
          BeginDate: card.querySelector(".ed-begin").value,
          EndDate: card.querySelector(".ed-end").value
        });
        if (!res.Saved) {
          toast("Vui lòng nhập đủ tiêu đề và ngày bắt đầu/kết thúc.", false);
        } else {
          toast("Đã lưu thông báo máy chủ!");
          loadEdictums();
        }
      } catch (e) {
        toast(e.message, false);
      }
    });

    card.querySelector(".ed-del").addEventListener("click", async function () {
      if (!n.ID) {
        card.remove();
        return;
      }
      if (!confirm("Xóa thông báo '" + card.querySelector(".ed-title").value + "'?")) return;
      try {
        const res = await api("DeleteEdictum", { ID: n.ID });
        if (res.Saved) {
          card.remove();
          toast("Đã xóa thông báo.");
        } else {
          toast("Xóa thất bại.", false);
        }
      } catch (e) {
        toast(e.message, false);
      }
    });

    box.prepend(card);
  }

  // --------------------------------------------------------------------------
  // Wire Events on DOM Ready
  // --------------------------------------------------------------------------
  document.addEventListener("DOMContentLoaded", function () {
    // Sidebar nav
    document.querySelectorAll(".nav-btn[data-view]").forEach(function (btn) {
      btn.addEventListener("click", function () { switchView(btn.dataset.view); });
    });

    $("btnRefreshDashboard").addEventListener("click", function () {
      loadDashboard();
      loadPlayers();
    });

    // Player list search & filter
    $("btnSearchPlayers").addEventListener("click", function () {
      state.playerPage = 1;
      loadPlayers();
    });
    $("playerSearchInput").addEventListener("keydown", function (ev) {
      if (ev.key === "Enter") {
        state.playerPage = 1;
        loadPlayers();
      }
    });
    $("playerFilterGroup").querySelectorAll(".seg-btn").forEach(function (btn) {
      btn.addEventListener("click", function () {
        $("playerFilterGroup").querySelectorAll(".seg-btn").forEach(function (b) { b.classList.remove("active"); });
        btn.classList.add("active");
        state.playerFilter = btn.dataset.filter;
        state.playerPage = 1;
        loadPlayers();
      });
    });
    $("btnPrevPlayers").addEventListener("click", function () {
      if (state.playerPage > 1) { state.playerPage--; loadPlayers(); }
    });
    $("btnNextPlayers").addEventListener("click", function () {
      state.playerPage++;
      loadPlayers();
    });

    // Back to list & reload profile
    $("btnBackToList").addEventListener("click", function () {
      $("charEditorSection").style.display = "none";
      $("charListPanel").style.display = "block";
      loadPlayers();
    });
    $("btnReloadCharDetail").addEventListener("click", function () {
      if (state.currentChar) openCharacter(state.currentChar.Character.UserID);
    });
    $("btnMailThisChar").addEventListener("click", function () {
      if (!state.currentChar) return;
      $("mailReceiver").value = state.currentChar.Character.NickName || state.currentChar.Character.UserName;
      switchView("mail");
    });

    // Account actions (Kick, Ban/Unban, Password reset)
    $("btnKickChar").addEventListener("click", async function () {
      if (!state.currentChar) return;
      const uid = state.currentChar.Character.UserID;
      try {
        const res = await api("AccountAction", { UserID: uid, Action: "kick", Value: "Quản trị viên ngắt kết nối.", Days: 0 });
        toast(res.Message, res.Saved);
        setTimeout(function () { openCharacter(uid); }, 400);
      } catch (e) { toast(e.message, false); }
    });

    $("btnToggleBanChar").addEventListener("click", async function () {
      if (!state.currentChar) return;
      const c = state.currentChar.Character;
      if (c.IsBanned) {
        const res = await api("AccountAction", { UserID: c.UserID, Action: "unban", Value: "", Days: 0 });
        toast(res.Message, res.Saved);
        openCharacter(c.UserID);
      } else {
        const reason = prompt("Nhập lý do khóa tài khoản '" + c.NickName + "':", "Vi phạm quy định");
        if (reason === null) return;
        const daysStr = prompt("Số ngày khóa (mặc định 3650 ngày = 10 năm):", "3650");
        if (daysStr === null) return;
        const res = await api("AccountAction", { UserID: c.UserID, Action: "ban", Value: reason, Days: parseInt(daysStr, 10) || 3650 });
        toast(res.Message, res.Saved);
        openCharacter(c.UserID);
      }
    });

    $("btnResetLoginPass").addEventListener("click", async function () {
      if (!state.currentChar) return;
      const c = state.currentChar.Character;
      const np = prompt("Nhập mật khẩu đăng nhập mới cho tài khoản '" + c.UserName + "':");
      if (!np) return;
      try {
        const res = await api("AccountAction", { UserID: c.UserID, Action: "reset_password", Value: np, Days: 0 });
        toast(res.Message, res.Saved);
      } catch (e) { toast(e.message, false); }
    });

    // Character subtabs
    $("charSubtabs").querySelectorAll(".subtab-btn").forEach(function (btn) {
      btn.addEventListener("click", function () {
        $("charSubtabs").querySelectorAll(".subtab-btn").forEach(function (b) { b.classList.remove("active"); });
        btn.classList.add("active");
        document.querySelectorAll(".subtab-pane").forEach(function (p) {
          p.classList.toggle("active", p.id === "subtab-" + btn.dataset.subtab);
        });
      });
    });

    // 1-Click Presets
    document.querySelectorAll("[data-preset]").forEach(function (btn) {
      btn.addEventListener("click", async function () {
        if (!state.currentChar) return;
        const uid = state.currentChar.Character.UserID;
        try {
          const res = await api("QuickPresetPlayer", { UserID: uid, Preset: btn.dataset.preset });
          toast(res.Message, res.Saved);
          if (res.Saved) await openCharacter(uid);
        } catch (e) { toast(e.message, false); }
      });
    });

    // Quick buff buttons & helper fills
    document.querySelectorAll("[data-buff-add]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        const delta = parseInt(btn.dataset.buffAdd, 10) || 0;
        ["edBonusAtt", "edBonusDef", "edBonusAgi", "edBonusLuk", "edBonusHp", "edBonusGuard"].forEach(function (id) {
          $(id).value = intVal(id, 0) + (id === "edBonusHp" ? delta * 3 : delta);
        });
      });
    });
    $("btnZeroCustomBuff").addEventListener("click", function () {
      ["edBonusAtt", "edBonusDef", "edBonusAgi", "edBonusLuk", "edBonusHp", "edBonusGuard"].forEach(function (id) {
        $(id).value = 0;
      });
    });
    $("btnFillMaxTexp").addEventListener("click", function () {
      ["edTexpAtt", "edTexpDef", "edTexpSpd", "edTexpLuk", "edTexpHp"].forEach(function (id) { $(id).value = 1280555; });
      $("edTexpCount").value = 0;
    });
    $("btnFillMaxTotemMoe").addEventListener("click", function () {
      $("edTotemStep").value = 350;
      $("edTotemHint").textContent = describeTotem(350);
      $("edEvoGrade").value = 70;
      $("edMoeWeapon").value = 50;
      $("edMoeHat").value = 50;
      $("edMoeClothes").value = 50;
    });
    $("edTotemStep").addEventListener("input", function () {
      $("edTotemHint").textContent = describeTotem($("edTotemStep").value);
    });
    $("edGrade").addEventListener("input", function () {
      $("edAutoSyncGp").checked = true;
    });

    $("btnSaveStats1").addEventListener("click", saveCharacterStats);
    $("btnSaveStats2").addEventListener("click", saveCharacterStats);

    // Bag filter & bulk equip upgrade
    $("bagFilterGroup").querySelectorAll(".seg-btn").forEach(function (btn) {
      btn.addEventListener("click", function () {
        $("bagFilterGroup").querySelectorAll(".seg-btn").forEach(function (b) { b.classList.remove("active"); });
        btn.classList.add("active");
        state.currentBagFilter = btn.dataset.bag;
        renderCharacterItems();
      });
    });

    $("btnMaxAllEquipped").addEventListener("click", async function () {
      if (!state.currentChar) return;
      const uid = state.currentChar.Character.UserID;
      const comp = intVal("bulkComposeVal", 50);
      try {
        const res = await api("MaxEquippedItems", {
          UserID: uid,
          StrengthenLevel: 15,
          ComposeValue: comp,
          MakeGold: true,
          MakePermanent: true
        });
        toast(res.Message, res.Saved);
        if (res.Saved) await openCharacter(uid);
      } catch (e) { toast(e.message, false); }
    });

    // Item Modal handlers
    $("btnCloseItemModal").addEventListener("click", function () { $("itemEditModal").classList.remove("open"); });
    $("itemEditModal").addEventListener("click", function (ev) {
      if (ev.target === $("itemEditModal")) $("itemEditModal").classList.remove("open");
    });
    $("btnModFill50").addEventListener("click", function () {
      $("modItemStr").value = 15;
      $("modItemValid").value = 0;
      ["modItemAtt", "modItemDef", "modItemAgi", "modItemLuk"].forEach(function (id) { $(id).value = 50; });
    });
    $("btnModFill999").addEventListener("click", function () {
      $("modItemStr").value = 15;
      $("modItemValid").value = 0;
      $("modItemGold").checked = true;
      ["modItemAtt", "modItemDef", "modItemAgi", "modItemLuk"].forEach(function (id) { $(id).value = 999; });
    });
    $("btnSaveCharItem").addEventListener("click", async function () {
      if (!state.currentChar || !state.editingItem) return;
      const uid = state.currentChar.Character.UserID;
      try {
        const res = await api("SavePlayerItem", {
          UserID: uid,
          ItemID: state.editingItem.ItemID,
          Count: intVal("modItemCount", 1),
          StrengthenLevel: intVal("modItemStr", 0),
          AttackCompose: intVal("modItemAtt", 0),
          DefendCompose: intVal("modItemDef", 0),
          AgilityCompose: intVal("modItemAgi", 0),
          LuckCompose: intVal("modItemLuk", 0),
          IsBinds: $("modItemBind").checked,
          ValidDate: intVal("modItemValid", 0),
          IsGold: $("modItemGold").checked,
          GoldValidDate: 0
        });
        toast(res.Message, res.Saved);
        $("itemEditModal").classList.remove("open");
        if (res.Saved) await openCharacter(uid);
      } catch (e) { toast(e.message, false); }
    });
    $("btnDeleteCharItem").addEventListener("click", async function () {
      if (!state.currentChar || !state.editingItem) return;
      if (!confirm("Xóa vật phẩm '" + state.editingItem.Name + "' khỏi nhân vật?")) return;
      const uid = state.currentChar.Character.UserID;
      try {
        const res = await api("DeletePlayerItem", { UserID: uid, ItemID: state.editingItem.ItemID });
        toast(res.Message, res.Saved);
        $("itemEditModal").classList.remove("open");
        if (res.Saved) await openCharacter(uid);
      } catch (e) { toast(e.message, false); }
    });

    // Mail & Catalog
    $("btnSearchCatalog").addEventListener("click", function () { state.catalogPage = 1; loadCatalog(); });
    $("catalogSearchInput").addEventListener("keydown", function (ev) {
      if (ev.key === "Enter") { state.catalogPage = 1; loadCatalog(); }
    });
    $("catalogCategorySelect").addEventListener("change", function () { state.catalogPage = 1; loadCatalog(); });
    $("btnPrevCatalog").addEventListener("click", function () {
      if (state.catalogPage > 1) { state.catalogPage--; loadCatalog(); }
    });
    $("btnNextCatalog").addEventListener("click", function () { state.catalogPage++; loadCatalog(); });
    $("btnClearMailItems").addEventListener("click", function () { state.mailItems = []; renderMailAttachments(); });

    $("btnSendAdminMail").addEventListener("click", async function () {
      const receiver = $("mailReceiver").value.trim();
      if (!receiver) {
        toast("Vui lòng nhập Tên nhân vật, Tài khoản hoặc ID người nhận.", false);
        return;
      }
      const itemsParam = state.mailItems.map(function (it) {
        return [
          it.TemplateID, Math.max(1, it.Count), Math.max(0, it.ValidDays),
          Math.min(15, Math.max(0, it.Strengthen)),
          Math.max(0, it.Attack), Math.max(0, it.Defend), Math.max(0, it.Agility), Math.max(0, it.Luck),
          it.IsBind, it.IsGold
        ].join(",");
      }).join("|");

      try {
        const res = await api("SendAdminMail", {
          Receiver: receiver,
          Title: $("mailTitle").value,
          Content: $("mailContent").value,
          Money: intVal("mailMoney", 0),
          Gold: intVal("mailGold", 0),
          GiftToken: intVal("mailGift", 0),
          ItemsParam: itemsParam
        });
        toast(res.Message, res.Sent);
      } catch (e) { toast(e.message, false); }
    });

    // Live Ops
    $("btnSendBroadcast").addEventListener("click", async function () {
      try {
        const res = await api("ServerBroadcast", { Message: $("broadcastInput").value });
        toast(res.Message, res.Sent);
        if (res.Sent) $("broadcastInput").value = "";
      } catch (e) { toast(e.message, false); }
    });

    $("reloadButtonsBar").querySelectorAll("[data-reload]").forEach(function (btn) {
      btn.addEventListener("click", async function () {
        try {
          const res = await api("ReloadServerData", { ReloadType: btn.dataset.reload });
          toast(res.Message, res.Reloaded);
        } catch (e) { toast(e.message, false); }
      });
    });

    $("btnAddEdictum").addEventListener("click", function () {
      appendEdictumCard({ ID: 0, Title: "", Text: "", BeginDate: isoDate(0), EndDate: isoDate(5) });
    });

    // Initial load
    loadDashboard();
    loadPlayers();
  });
})();
