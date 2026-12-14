using System;
using System.Collections.Generic;
using System.Configuration;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Bussiness.CenterService;
using Bussiness.Managers;
using Bussiness.Protocol;
using log4net;
using MySqlConnector;
using SqlDataProvider.Data;

namespace GameAdmin.Web
{
    /// <summary>
    /// Direct character, inventory, pet, catalog, and live-server administration for GameAdmin.Web.
    /// Uses parameterized queries against Project_Player34, Project_Game34, and Db_Membership and
    /// hot-syncs online players through CenterService ("player:stats/items/pets:<UserID>").
    /// </summary>
    public static class CharacterAdminService
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly Dictionary<int, string> EquipSlotNames = new Dictionary<int, string>
        {
            [0] = "Nón",
            [1] = "Kính",
            [2] = "Tóc",
            [3] = "Mặt",
            [4] = "Áo",
            [5] = "Mắt / Trang điểm",
            [6] = "Vũ khí",
            [7] = "Vòng tay 1",
            [8] = "Vòng tay 2",
            [9] = "Nhẫn 1",
            [10] = "Nhẫn 2",
            [11] = "Bộ trang phục",
            [12] = "Dây chuyền",
            [13] = "Cánh",
            [14] = "Bong bóng chat",
            [15] = "Vũ khí phụ",
            [16] = "Nhẫn cưới",
            [17] = "Giảm sát thương",
            [18] = "Đá hồi máu",
        };

        private static MySqlConnection OpenPlayerDb() => OpenConn("conString");
        private static MySqlConnection OpenGameDb() => OpenConn("crosszoneString");
        private static MySqlConnection OpenMemberDb() => OpenConn("membershipDb");

        private static MySqlConnection OpenConn(string key)
        {
            string cs = ConfigurationManager.AppSettings[key];
            if (string.IsNullOrWhiteSpace(cs))
            {
                throw new InvalidOperationException("Chưa cấu hình chuỗi kết nối '" + key + "' trong appSettings.local.config.");
            }
            MySqlConnection conn = new MySqlConnection(cs);
            conn.Open();
            return conn;
        }

        private static bool TryCenterReload(string command)
        {
            try
            {
                using CenterServiceClient center = new CenterServiceClient();
                return center.Reload(command);
            }
            catch (Exception ex)
            {
                log.Debug("CenterService reload '" + command + "' skipped: " + ex.Message);
                return false;
            }
        }

        private static void FlushIfOnline(int userId, int state)
        {
            if (state != 0 && TryCenterReload("player:save:" + userId))
            {
                Thread.Sleep(120);
            }
        }

        public static object GetDashboardSummary()
        {
            int totalAccounts = 0;
            try
            {
                using MySqlConnection memConn = OpenMemberDb();
                using MySqlCommand cmd = new MySqlCommand("SELECT COUNT(*) FROM `Mem_Users`", memConn);
                totalAccounts = Convert.ToInt32(cmd.ExecuteScalar());
            }
            catch (Exception ex)
            {
                log.Warn("Cannot count Mem_Users: " + ex.Message);
            }

            int totalCharacters = 0;
            int onlineCharacters = 0;
            int bannedCharacters = 0;
            List<object> topPlayers = new List<object>();

            using (MySqlConnection conn = OpenPlayerDb())
            {
                using (MySqlCommand cmd = new MySqlCommand(@"
                    SELECT
                        COUNT(*) AS TotalChars,
                        SUM(CASE WHEN `State` <> 0 THEN 1 ELSE 0 END) AS OnlineChars,
                        SUM(CASE WHEN `ForbidDate` > NOW() THEN 1 ELSE 0 END) AS BannedChars
                    FROM `Sys_Users_Detail`
                    WHERE `IsExist` = 1 AND `NickName` <> ''", conn))
                using (MySqlDataReader r = cmd.ExecuteReader())
                {
                    if (r.Read())
                    {
                        totalCharacters = r.IsDBNull(0) ? 0 : Convert.ToInt32(r.GetValue(0));
                        onlineCharacters = r.IsDBNull(1) ? 0 : Convert.ToInt32(r.GetValue(1));
                        bannedCharacters = r.IsDBNull(2) ? 0 : Convert.ToInt32(r.GetValue(2));
                    }
                }

                using (MySqlCommand cmd = new MySqlCommand(@"
                    SELECT d.`UserID`, d.`UserName`, d.`NickName`, d.`Grade`, d.`FightPower`,
                           d.`Money`, d.`Gold`, d.`GiftToken`, d.`State`, IFNULL(v.`VIPLevel`, 0) AS VIPLevel
                    FROM `Sys_Users_Detail` d
                    LEFT JOIN `Sys_VIP_Info` v ON v.`UserID` = d.`UserID`
                    WHERE d.`IsExist` = 1 AND d.`NickName` <> ''
                    ORDER BY d.`State` DESC, d.`FightPower` DESC, d.`Grade` DESC
                    LIMIT 10", conn))
                using (MySqlDataReader r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        topPlayers.Add(new
                        {
                            UserID = r.GetInt32("UserID"),
                            UserName = r["UserName"]?.ToString() ?? "",
                            NickName = r["NickName"]?.ToString() ?? "",
                            Grade = r.GetInt32("Grade"),
                            FightPower = r.GetInt32("FightPower"),
                            Money = r.GetInt32("Money"),
                            Gold = r.GetInt32("Gold"),
                            GiftToken = r.GetInt32("GiftToken"),
                            Online = r.GetInt32("State") != 0,
                            VIPLevel = Convert.ToInt32(r["VIPLevel"]),
                        });
                    }
                }
            }

            bool centerOnline = false;
            List<object> servers = new List<object>();
            try
            {
                using CenterServiceClient center = new CenterServiceClient();
                ServerData[] list = center.GetServerList();
                centerOnline = true;
                if (list != null)
                {
                    foreach (ServerData s in list)
                    {
                        servers.Add(new { s.Id, s.Name, s.Ip, s.Port, s.State, s.Online });
                    }
                }
            }
            catch
            {
                centerOnline = false;
            }

            return new
            {
                TotalAccounts = totalAccounts,
                TotalCharacters = totalCharacters,
                OnlineCharacters = onlineCharacters,
                BannedCharacters = bannedCharacters,
                CenterOnline = centerOnline,
                Servers = servers,
                TopPlayers = topPlayers,
            };
        }

        public static object SearchPlayers(string Query, string Filter, int Page, int PageSize)
        {
            string q = (Query ?? "").Trim();
            string filter = (Filter ?? "all").Trim().ToLowerInvariant();
            int page = Math.Max(1, Page);
            int size = Math.Clamp(PageSize <= 0 ? 20 : PageSize, 5, 100);
            int offset = (page - 1) * size;

            StringBuilder where = new StringBuilder("WHERE d.`IsExist` = 1");
            if (filter == "online")
            {
                where.Append(" AND d.`State` <> 0");
            }
            else if (filter == "banned")
            {
                where.Append(" AND d.`ForbidDate` > NOW()");
            }
            else if (filter == "vip")
            {
                where.Append(" AND IFNULL(v.`VIPLevel`, 0) > 0");
            }

            bool hasId = int.TryParse(q, out int idQuery);
            if (q.Length > 0)
            {
                where.Append(hasId
                    ? " AND (d.`UserID` = @id OR d.`UserName` LIKE @like OR d.`NickName` LIKE @like)"
                    : " AND (d.`UserName` LIKE @like OR d.`NickName` LIKE @like)");
            }

            using MySqlConnection conn = OpenPlayerDb();
            int total;
            using (MySqlCommand countCmd = new MySqlCommand(
                "SELECT COUNT(*) FROM `Sys_Users_Detail` d LEFT JOIN `Sys_VIP_Info` v ON v.`UserID` = d.`UserID` " + where, conn))
            {
                if (q.Length > 0)
                {
                    countCmd.Parameters.AddWithValue("@like", "%" + q + "%");
                    if (hasId) countCmd.Parameters.AddWithValue("@id", idQuery);
                }
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            List<object> items = new List<object>();
            using (MySqlCommand cmd = new MySqlCommand(@"
                SELECT d.`UserID`, d.`UserName`, d.`NickName`, d.`Sex`, d.`Grade`, d.`GP`, d.`FightPower`,
                       d.`Money`, d.`MoneyLock`, d.`Gold`, d.`GiftToken`, d.`State`, d.`ForbidDate`, d.`LastDate`,
                       IFNULL(v.`VIPLevel`, 0) AS VIPLevel,
                       IFNULL(f.`Attack`, 0) AS Attack, IFNULL(f.`Defence`, 0) AS Defence,
                       IFNULL(f.`Agility`, 0) AS Agility, IFNULL(f.`Luck`, 0) AS Luck, IFNULL(f.`HP`, 0) AS HP
                FROM `Sys_Users_Detail` d
                LEFT JOIN `Sys_VIP_Info` v ON v.`UserID` = d.`UserID`
                LEFT JOIN `Sys_Users_Fight` f ON f.`UserID` = d.`UserID`
                " + where + @"
                ORDER BY d.`State` DESC, d.`LastDate` DESC, d.`UserID` DESC
                LIMIT @limit OFFSET @offset", conn))
            {
                if (q.Length > 0)
                {
                    cmd.Parameters.AddWithValue("@like", "%" + q + "%");
                    if (hasId) cmd.Parameters.AddWithValue("@id", idQuery);
                }
                cmd.Parameters.AddWithValue("@limit", size);
                cmd.Parameters.AddWithValue("@offset", offset);

                using MySqlDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    DateTime forbid = r.IsDBNull(r.GetOrdinal("ForbidDate")) ? DateTime.MinValue : r.GetDateTime("ForbidDate");
                    DateTime lastDate = r.IsDBNull(r.GetOrdinal("LastDate")) ? DateTime.MinValue : r.GetDateTime("LastDate");
                    items.Add(new
                    {
                        UserID = r.GetInt32("UserID"),
                        UserName = r["UserName"]?.ToString() ?? "",
                        NickName = r["NickName"]?.ToString() ?? "(Chưa đặt tên)",
                        Sex = Convert.ToBoolean(r["Sex"]),
                        Grade = r.GetInt32("Grade"),
                        GP = r.GetInt32("GP"),
                        FightPower = r.GetInt32("FightPower"),
                        Money = r.GetInt32("Money"),
                        MoneyLock = r.GetInt32("MoneyLock"),
                        Gold = r.GetInt32("Gold"),
                        GiftToken = r.GetInt32("GiftToken"),
                        Online = r.GetInt32("State") != 0,
                        IsBanned = forbid > DateTime.Now,
                        ForbidUntil = forbid > DateTime.Now ? forbid.ToString("yyyy-MM-dd HH:mm") : "",
                        LastDate = lastDate > DateTime.MinValue ? lastDate.ToString("yyyy-MM-dd HH:mm") : "",
                        VIPLevel = Convert.ToInt32(r["VIPLevel"]),
                        Attack = Convert.ToInt32(r["Attack"]),
                        Defence = Convert.ToInt32(r["Defence"]),
                        Agility = Convert.ToInt32(r["Agility"]),
                        Luck = Convert.ToInt32(r["Luck"]),
                        HP = Convert.ToInt32(r["HP"]),
                    });
                }
            }

            return new { Total = total, Page = page, PageSize = size, Items = items };
        }

        public static object GetPlayerDetail(int UserID)
        {
            using MySqlConnection conn = OpenPlayerDb();
            int initialState = 0;
            using (MySqlCommand stateCmd = new MySqlCommand("SELECT `State` FROM `Sys_Users_Detail` WHERE `UserID` = @id LIMIT 1", conn))
            {
                stateCmd.Parameters.AddWithValue("@id", UserID);
                object sv = stateCmd.ExecuteScalar();
                if (sv == null)
                {
                    return new { Found = false, Message = "Không tìm thấy nhân vật ID " + UserID };
                }
                initialState = Convert.ToInt32(sv);
            }

            FlushIfOnline(UserID, initialState);

            object character = null;
            using (MySqlCommand cmd = new MySqlCommand(@"
                SELECT d.`UserID`, d.`UserName`, d.`NickName`, d.`Sex`, d.`Grade`, d.`GP`,
                       d.`Money`, d.`MoneyLock`, d.`Gold`, d.`GiftToken`, d.`Offer`, d.`myHonor`,
                       d.`Score`, d.`petScore`, d.`damageScores`, d.`hardCurrency`, d.`AchievementPoint`,
                       d.`Honor`, d.`totemId`, d.`evolutionGrade`, d.`evolutionExp`, d.`necklaceExp`,
                       d.`Win`, d.`Total`, d.`Escape`, d.`State`, d.`ForbidDate`, d.`ForbidReason`,
                       d.`PasswordTwo`, d.`PvePermission`, d.`FightPower`, d.`LastDate`,
                       IFNULL(f.`Attack`, 0) AS Attack, IFNULL(f.`Defence`, 0) AS Defence,
                       IFNULL(f.`Agility`, 0) AS Agility, IFNULL(f.`Luck`, 0) AS Luck, IFNULL(f.`HP`, 0) AS HP,
                       IFNULL(v.`typeVIP`, 0) AS typeVIP, IFNULL(v.`VIPLevel`, 0) AS VIPLevel,
                       IFNULL(v.`VIPExp`, 0) AS VIPExp, v.`VIPExpireDay`,
                       IFNULL(t.`attTexpExp`, 0) AS attTexpExp, IFNULL(t.`defTexpExp`, 0) AS defTexpExp,
                       IFNULL(t.`spdTexpExp`, 0) AS spdTexpExp, IFNULL(t.`lukTexpExp`, 0) AS lukTexpExp,
                       IFNULL(t.`hpTexpExp`, 0) AS hpTexpExp, IFNULL(t.`texpCount`, 0) AS texpCount
                FROM `Sys_Users_Detail` d
                LEFT JOIN `Sys_Users_Fight` f ON f.`UserID` = d.`UserID`
                LEFT JOIN `Sys_VIP_Info` v ON v.`UserID` = d.`UserID`
                LEFT JOIN `Sys_Users_Texp` t ON t.`UserID` = d.`UserID`
                WHERE d.`UserID` = @id
                LIMIT 1", conn))
            {
                cmd.Parameters.AddWithValue("@id", UserID);
                using MySqlDataReader r = cmd.ExecuteReader();
                if (!r.Read())
                {
                    return new { Found = false, Message = "Không tìm thấy nhân vật ID " + UserID };
                }
                DateTime forbid = r.IsDBNull(r.GetOrdinal("ForbidDate")) ? DateTime.MinValue : r.GetDateTime("ForbidDate");
                DateTime vipExpire = r.IsDBNull(r.GetOrdinal("VIPExpireDay")) ? DateTime.Now : r.GetDateTime("VIPExpireDay");
                DateTime lastDate = r.IsDBNull(r.GetOrdinal("LastDate")) ? DateTime.MinValue : r.GetDateTime("LastDate");
                string pwd2 = r.IsDBNull(r.GetOrdinal("PasswordTwo")) ? "" : (r["PasswordTwo"]?.ToString() ?? "");

                character = new
                {
                    UserID = r.GetInt32("UserID"),
                    UserName = r["UserName"]?.ToString() ?? "",
                    NickName = r["NickName"]?.ToString() ?? "",
                    Sex = Convert.ToBoolean(r["Sex"]),
                    Grade = r.GetInt32("Grade"),
                    GP = r.GetInt32("GP"),
                    Money = r.GetInt32("Money"),
                    MoneyLock = r.GetInt32("MoneyLock"),
                    Gold = r.GetInt32("Gold"),
                    GiftToken = r.GetInt32("GiftToken"),
                    Offer = r.GetInt32("Offer"),
                    MyHonor = r.GetInt32("myHonor"),
                    Score = r.GetInt32("Score"),
                    PetScore = r.GetInt32("petScore"),
                    DamageScores = r.GetInt32("damageScores"),
                    HardCurrency = r.GetInt32("hardCurrency"),
                    AchievementPoint = r.GetInt32("AchievementPoint"),
                    Honor = r["Honor"]?.ToString() ?? "",
                    TotemId = r.GetInt32("totemId"),
                    TotemStep = r.GetInt32("totemId") >= 10001 ? r.GetInt32("totemId") - 10000 : 0,
                    EvolutionGrade = r.GetInt32("evolutionGrade"),
                    EvolutionExp = r.GetInt32("evolutionExp"),
                    NecklaceExp = r.GetInt32("necklaceExp"),
                    Win = r.GetInt32("Win"),
                    Total = r.GetInt32("Total"),
                    Escape = r.GetInt32("Escape"),
                    Online = r.GetInt32("State") != 0,
                    IsBanned = forbid > DateTime.Now,
                    ForbidDate = forbid > DateTime.Now ? forbid.ToString("yyyy-MM-dd HH:mm") : "",
                    ForbidReason = r["ForbidReason"]?.ToString() ?? "",
                    HasPasswordTwo = !string.IsNullOrEmpty(pwd2),
                    PvePermission = r["PvePermission"]?.ToString() ?? "",
                    FightPower = r.GetInt32("FightPower"),
                    LastDate = lastDate > DateTime.MinValue ? lastDate.ToString("yyyy-MM-dd HH:mm") : "",
                    Attack = Convert.ToInt32(r["Attack"]),
                    Defence = Convert.ToInt32(r["Defence"]),
                    Agility = Convert.ToInt32(r["Agility"]),
                    Luck = Convert.ToInt32(r["Luck"]),
                    HP = Convert.ToInt32(r["HP"]),
                    TypeVIP = Convert.ToInt32(r["typeVIP"]),
                    VIPLevel = Convert.ToInt32(r["VIPLevel"]),
                    VIPExp = Convert.ToInt32(r["VIPExp"]),
                    VIPExpireDay = vipExpire.ToString("yyyy-MM-dd"),
                    AttTexpExp = Convert.ToInt32(r["attTexpExp"]),
                    DefTexpExp = Convert.ToInt32(r["defTexpExp"]),
                    SpdTexpExp = Convert.ToInt32(r["spdTexpExp"]),
                    LukTexpExp = Convert.ToInt32(r["lukTexpExp"]),
                    HpTexpExp = Convert.ToInt32(r["hpTexpExp"]),
                    TexpCount = Convert.ToInt32(r["texpCount"]),
                };
            }

            // Custom Admin Stat Boost (stored in Sys_User_Rank with NewTitleID = -1)
            int bonusAtt = 0, bonusDef = 0, bonusAgi = 0, bonusLuk = 0, bonusHp = 0, bonusGuard = 0;
            using (MySqlCommand cmd = new MySqlCommand(@"
                SELECT `Attack`, `Defence`, `Agility`, `Luck`, `HP`, `Guard`
                FROM `Sys_User_Rank`
                WHERE `UserID` = @id AND `NewTitleID` = -1 AND `IsExit` = 1
                ORDER BY `ID` DESC LIMIT 1", conn))
            {
                cmd.Parameters.AddWithValue("@id", UserID);
                using MySqlDataReader r = cmd.ExecuteReader();
                if (r.Read())
                {
                    bonusAtt = r.GetInt32("Attack");
                    bonusDef = r.GetInt32("Defence");
                    bonusAgi = r.GetInt32("Agility");
                    bonusLuk = r.GetInt32("Luck");
                    bonusHp = r.GetInt32("HP");
                    bonusGuard = r.GetInt32("Guard");
                }
            }

            // EatPets (Manh hóa)
            int weaponLevel = 0, weaponExp = 0, hatLevel = 0, hatExp = 0, clothesLevel = 0, clothesExp = 0;
            using (MySqlCommand cmd = new MySqlCommand(@"
                SELECT `weaponLevel`, `weaponExp`, `hatLevel`, `hatExp`, `clothesLevel`, `clothesExp`
                FROM `Sys_Eat_Pets` WHERE `UserID` = @id LIMIT 1", conn))
            {
                cmd.Parameters.AddWithValue("@id", UserID);
                using MySqlDataReader r = cmd.ExecuteReader();
                if (r.Read())
                {
                    weaponLevel = r.GetInt32("weaponLevel");
                    weaponExp = r.GetInt32("weaponExp");
                    hatLevel = r.GetInt32("hatLevel");
                    hatExp = r.GetInt32("hatExp");
                    clothesLevel = r.GetInt32("clothesLevel");
                    clothesExp = r.GetInt32("clothesExp");
                }
            }

            // Items (Equipped + Bags)
            List<object> items = new List<object>();
            using (MySqlCommand cmd = new MySqlCommand(@"
                SELECT `ItemID`, `BagType`, `TemplateID`, `Place`, `Count`, `StrengthenLevel`,
                       `AttackCompose`, `DefendCompose`, `AgilityCompose`, `LuckCompose`,
                       `IsBinds`, `ValidDate`, `isGold`, `goldValidDate`, `goldBeginTime`, `latentEnergyCurStr`
                FROM `Sys_Users_Goods`
                WHERE `UserID` = @id AND `IsExist` = 1
                ORDER BY `BagType` ASC, `Place` ASC", conn))
            {
                cmd.Parameters.AddWithValue("@id", UserID);
                using MySqlDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    int tplId = r.GetInt32("TemplateID");
                    int bagType = r.GetInt32("BagType");
                    int place = r.GetInt32("Place");
                    int goldDays = r.GetInt32("goldValidDate");
                    DateTime goldBegin = r["goldBeginTime"] is DateTime gdt ? gdt : DateTime.Now;
                    bool isGoldActive = goldDays > 0 && goldBegin.AddDays(goldDays) > DateTime.Now;
                    ItemTemplateInfo tpl = ItemMgr.FindItemTemplate(tplId);
                    string slotLabel = bagType == 0 && place < 31
                        ? (EquipSlotNames.TryGetValue(place, out string sName) ? "Đang mặc: " + sName : "Đang mặc #" + place)
                        : ("Ô " + place);
                    items.Add(new
                    {
                        ItemID = r.GetInt32("ItemID"),
                        BagType = bagType,
                        Place = place,
                        IsEquipped = bagType == 0 && place < 31,
                        SlotLabel = slotLabel,
                        TemplateID = tplId,
                        Name = tpl?.Name ?? ("Item #" + tplId),
                        CategoryID = tpl?.CategoryID ?? 0,
                        Icon = ItemHtml.IconUrl(tpl),
                        CanStrengthen = tpl?.CanStrengthen ?? false,
                        CanCompose = tpl?.CanCompose ?? false,
                        Count = r.GetInt32("Count"),
                        StrengthenLevel = r.GetInt32("StrengthenLevel"),
                        AttackCompose = r.GetInt32("AttackCompose"),
                        DefendCompose = r.GetInt32("DefendCompose"),
                        AgilityCompose = r.GetInt32("AgilityCompose"),
                        LuckCompose = r.GetInt32("LuckCompose"),
                        IsBinds = Convert.ToBoolean(r["IsBinds"]),
                        ValidDate = r.GetInt32("ValidDate"),
                        IsGold = isGoldActive,
                        GoldValidDate = goldDays,
                        LatentEnergy = r["latentEnergyCurStr"]?.ToString() ?? "0,0,0,0",
                    });
                }
            }

            // Pets
            List<object> pets = new List<object>();
            using (MySqlCommand cmd = new MySqlCommand(@"
                SELECT `ID`, `TemplateID`, `Name`, `Level`, `GP`, `Hunger`, `PetHappyStar`, `IsEquip`, `Place`,
                       `Attack`, `Defence`, `Agility`, `Luck`, `Blood`,
                       `AttackGrow`, `DefenceGrow`, `AgilityGrow`, `LuckGrow`, `BloodGrow`
                FROM `Sys_Users_Pet`
                WHERE `UserID` = @id AND `IsExit` = 1
                ORDER BY `IsEquip` DESC, `Place` ASC", conn))
            {
                cmd.Parameters.AddWithValue("@id", UserID);
                using MySqlDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    pets.Add(new
                    {
                        ID = r.GetInt32("ID"),
                        TemplateID = r.GetInt32("TemplateID"),
                        Name = r["Name"]?.ToString() ?? "Pet",
                        Level = r.GetInt32("Level"),
                        GP = r.GetInt32("GP"),
                        Hunger = r.GetInt32("Hunger"),
                        Star = r.GetInt32("PetHappyStar"),
                        IsEquip = Convert.ToBoolean(r["IsEquip"]),
                        Place = r.GetInt32("Place"),
                        Attack = r.GetInt32("Attack"),
                        Defence = r.GetInt32("Defence"),
                        Agility = r.GetInt32("Agility"),
                        Luck = r.GetInt32("Luck"),
                        Blood = r.GetInt32("Blood"),
                        AttackGrow = r.GetInt32("AttackGrow"),
                        DefenceGrow = r.GetInt32("DefenceGrow"),
                        AgilityGrow = r.GetInt32("AgilityGrow"),
                        LuckGrow = r.GetInt32("LuckGrow"),
                        BloodGrow = r.GetInt32("BloodGrow"),
                    });
                }
            }

            return new
            {
                Found = true,
                Character = character,
                CustomBuff = new
                {
                    Attack = bonusAtt,
                    Defence = bonusDef,
                    Agility = bonusAgi,
                    Luck = bonusLuk,
                    HP = bonusHp,
                    Guard = bonusGuard,
                },
                EatPets = new
                {
                    WeaponLevel = weaponLevel,
                    WeaponExp = weaponExp,
                    HatLevel = hatLevel,
                    HatExp = hatExp,
                    ClothesLevel = clothesLevel,
                    ClothesExp = clothesExp,
                },
                Items = items,
                Pets = pets,
            };
        }

        private static int LookupLevelGp(int grade)
        {
            using MySqlConnection gameConn = OpenGameDb();
            using MySqlCommand cmd = new MySqlCommand("SELECT `GP` FROM `LevelInfo` WHERE `Grade` = @g LIMIT 1", gameConn);
            cmd.Parameters.AddWithValue("@g", Math.Clamp(grade, 1, 60));
            object v = cmd.ExecuteScalar();
            return v == null ? 1 : Convert.ToInt32(v);
        }

        private static int LookupEvolutionExp(int evoGrade)
        {
            if (evoGrade <= 0) return 0;
            using MySqlConnection gameConn = OpenGameDb();
            using MySqlCommand cmd = new MySqlCommand("SELECT `Exp` FROM `Pet_Fight_Property` WHERE `ID` = @g LIMIT 1", gameConn);
            cmd.Parameters.AddWithValue("@g", Math.Clamp(evoGrade, 1, 70));
            object v = cmd.ExecuteScalar();
            return v == null ? 0 : Convert.ToInt32(v);
        }

        private static int LookupMoeExp(int moeLevel)
        {
            if (moeLevel <= 0) return 0;
            using MySqlConnection gameConn = OpenGameDb();
            using MySqlCommand cmd = new MySqlCommand("SELECT `Exp` FROM `Pet_Moe_Property` WHERE `Level` = @l LIMIT 1", gameConn);
            cmd.Parameters.AddWithValue("@l", Math.Clamp(moeLevel, 1, 50));
            object v = cmd.ExecuteScalar();
            return v == null ? 0 : Convert.ToInt32(v);
        }

        private static int LookupPetGp(int petLevel)
        {
            if (petLevel <= 1) return 0;
            using MySqlConnection gameConn = OpenGameDb();
            using MySqlCommand cmd = new MySqlCommand("SELECT `GP` FROM `Pet_Level` WHERE `Level` = @l LIMIT 1", gameConn);
            cmd.Parameters.AddWithValue("@l", Math.Clamp(petLevel, 1, 70));
            object v = cmd.ExecuteScalar();
            return v == null ? 0 : Convert.ToInt32(v);
        }

        public static object SavePlayerStats(
            int UserID, string NickName, bool Sex, int Grade, int GP, bool AutoSyncGP,
            int Money, int MoneyLock, int Gold, int GiftToken, int Offer, int MyHonor,
            int Score, int PetScore, int DamageScores, int HardCurrency, int AchievementPoint,
            string Honor, int TotemStep, int EvolutionGrade, int NecklaceExp,
            int TypeVIP, int VIPLevel, int VIPExp, string VIPExpireDay,
            int AttTexpExp, int DefTexpExp, int SpdTexpExp, int LukTexpExp, int HpTexpExp, int TexpCount,
            int WeaponMoeLevel, int HatMoeLevel, int ClothesMoeLevel,
            int BonusAttack, int BonusDefence, int BonusAgility, int BonusLuck, int BonusHP, int BonusGuard)
        {
            string cleanNick = (NickName ?? "").Trim().Replace(",", "");
            if (cleanNick.Length == 0)
            {
                return new { Saved = false, Message = "Tên nhân vật không được để trống." };
            }

            int clampedGrade = Math.Clamp(Grade, 1, 60);
            int finalGp = AutoSyncGP ? LookupLevelGp(clampedGrade) : Math.Max(0, GP);
            int clampedTotemStep = Math.Clamp(TotemStep, 0, 350);
            int totemId = clampedTotemStep == 0 ? 0 : 10000 + clampedTotemStep;
            int clampedEvo = Math.Clamp(EvolutionGrade, 0, 70);
            int evoExp = LookupEvolutionExp(clampedEvo);
            int clampedVipLv = Math.Clamp(VIPLevel, 0, 12);
            int clampedVipType = clampedVipLv == 0 ? 0 : Math.Clamp(TypeVIP <= 0 ? 2 : TypeVIP, 0, 2);
            if (!DateTime.TryParse(VIPExpireDay, out DateTime vipExpire))
            {
                vipExpire = DateTime.Now.AddYears(1);
            }

            int wLv = Math.Clamp(WeaponMoeLevel, 0, 50);
            int hLv = Math.Clamp(HatMoeLevel, 0, 50);
            int cLv = Math.Clamp(ClothesMoeLevel, 0, 50);
            int wExp = LookupMoeExp(wLv);
            int hExp = LookupMoeExp(hLv);
            int cExp = LookupMoeExp(cLv);

            using (MySqlConnection conn = OpenPlayerDb())
            {
                // Ensure NickName does not collide with another character
                using (MySqlCommand dup = new MySqlCommand(
                    "SELECT COUNT(*) FROM `Sys_Users_Detail` WHERE `NickName` = @nick AND `UserID` <> @id", conn))
                {
                    dup.Parameters.AddWithValue("@nick", cleanNick);
                    dup.Parameters.AddWithValue("@id", UserID);
                    if (Convert.ToInt32(dup.ExecuteScalar()) > 0)
                    {
                        return new { Saved = false, Message = "Tên nhân vật '" + cleanNick + "' đã được người khác sử dụng." };
                    }
                }

                using MySqlTransaction tx = conn.BeginTransaction();

                using (MySqlCommand cmd = new MySqlCommand(@"
                    UPDATE `Sys_Users_Detail`
                    SET `NickName` = @nick, `Sex` = @sex, `Grade` = @grade, `GP` = @gp,
                        `Money` = @money, `MoneyLock` = @moneyLock, `Gold` = @gold, `GiftToken` = @gift,
                        `Offer` = @offer, `myHonor` = @myHonor, `Score` = @score, `petScore` = @petScore,
                        `damageScores` = @dmgScore, `hardCurrency` = @hardCur, `AchievementPoint` = @ach,
                        `Honor` = @honor, `totemId` = @totem, `evolutionGrade` = @evoGrade, `evolutionExp` = @evoExp,
                        `necklaceExp` = @neckExp
                    WHERE `UserID` = @id", conn, tx))
                {
                    cmd.Parameters.AddWithValue("@nick", cleanNick);
                    cmd.Parameters.AddWithValue("@sex", Sex ? 1 : 0);
                    cmd.Parameters.AddWithValue("@grade", clampedGrade);
                    cmd.Parameters.AddWithValue("@gp", finalGp);
                    cmd.Parameters.AddWithValue("@money", Math.Max(0, Money));
                    cmd.Parameters.AddWithValue("@moneyLock", Math.Max(0, MoneyLock));
                    cmd.Parameters.AddWithValue("@gold", Math.Max(0, Gold));
                    cmd.Parameters.AddWithValue("@gift", Math.Max(0, GiftToken));
                    cmd.Parameters.AddWithValue("@offer", Math.Max(0, Offer));
                    cmd.Parameters.AddWithValue("@myHonor", Math.Max(0, MyHonor));
                    cmd.Parameters.AddWithValue("@score", Math.Max(0, Score));
                    cmd.Parameters.AddWithValue("@petScore", Math.Max(0, PetScore));
                    cmd.Parameters.AddWithValue("@dmgScore", Math.Max(0, DamageScores));
                    cmd.Parameters.AddWithValue("@hardCur", Math.Max(0, HardCurrency));
                    cmd.Parameters.AddWithValue("@ach", Math.Max(0, AchievementPoint));
                    cmd.Parameters.AddWithValue("@honor", (Honor ?? "").Trim());
                    cmd.Parameters.AddWithValue("@totem", totemId);
                    cmd.Parameters.AddWithValue("@evoGrade", clampedEvo);
                    cmd.Parameters.AddWithValue("@evoExp", evoExp);
                    cmd.Parameters.AddWithValue("@neckExp", Math.Max(0, NecklaceExp));
                    cmd.Parameters.AddWithValue("@id", UserID);
                    cmd.ExecuteNonQuery();
                }

                // Sys_VIP_Info upsert
                using (MySqlCommand cmd = new MySqlCommand(@"
                    INSERT INTO `Sys_VIP_Info` (`UserID`, `typeVIP`, `VIPLevel`, `VIPExp`, `VIPExpireDay`, `LastVIPPackTime`, `VIPLastdate`)
                    VALUES (@id, @type, @lv, @exp, @expDay, NOW(), NOW())
                    ON DUPLICATE KEY UPDATE `typeVIP` = @type, `VIPLevel` = @lv, `VIPExp` = @exp, `VIPExpireDay` = @expDay", conn, tx))
                {
                    cmd.Parameters.AddWithValue("@id", UserID);
                    cmd.Parameters.AddWithValue("@type", clampedVipType);
                    cmd.Parameters.AddWithValue("@lv", clampedVipLv);
                    cmd.Parameters.AddWithValue("@exp", Math.Max(0, VIPExp));
                    cmd.Parameters.AddWithValue("@expDay", vipExpire);
                    cmd.ExecuteNonQuery();
                }

                // Sys_Users_Texp upsert
                using (MySqlCommand cmd = new MySqlCommand(@"
                    INSERT INTO `Sys_Users_Texp` (`UserID`, `attTexpExp`, `defTexpExp`, `spdTexpExp`, `lukTexpExp`, `hpTexpExp`, `texpCount`, `texpTaskDate`)
                    VALUES (@id, @att, @def, @spd, @luk, @hp, @cnt, NOW())
                    ON DUPLICATE KEY UPDATE `attTexpExp` = @att, `defTexpExp` = @def, `spdTexpExp` = @spd,
                        `lukTexpExp` = @luk, `hpTexpExp` = @hp, `texpCount` = @cnt", conn, tx))
                {
                    cmd.Parameters.AddWithValue("@id", UserID);
                    cmd.Parameters.AddWithValue("@att", Math.Max(0, AttTexpExp));
                    cmd.Parameters.AddWithValue("@def", Math.Max(0, DefTexpExp));
                    cmd.Parameters.AddWithValue("@spd", Math.Max(0, SpdTexpExp));
                    cmd.Parameters.AddWithValue("@luk", Math.Max(0, LukTexpExp));
                    cmd.Parameters.AddWithValue("@hp", Math.Max(0, HpTexpExp));
                    cmd.Parameters.AddWithValue("@cnt", Math.Max(0, TexpCount));
                    cmd.ExecuteNonQuery();
                }

                // Sys_Eat_Pets upsert (no unique key on UserID in schema, so update or insert)
                using (MySqlCommand checkEat = new MySqlCommand("SELECT `ID` FROM `Sys_Eat_Pets` WHERE `UserID` = @id LIMIT 1", conn, tx))
                {
                    checkEat.Parameters.AddWithValue("@id", UserID);
                    object eatId = checkEat.ExecuteScalar();
                    string eatSql = eatId != null
                        ? "UPDATE `Sys_Eat_Pets` SET `weaponLevel`=@wl,`weaponExp`=@we,`hatLevel`=@hl,`hatExp`=@he,`clothesLevel`=@cl,`clothesExp`=@ce WHERE `UserID`=@id"
                        : "INSERT INTO `Sys_Eat_Pets` (`UserID`,`weaponLevel`,`weaponExp`,`hatLevel`,`hatExp`,`clothesLevel`,`clothesExp`) VALUES (@id,@wl,@we,@hl,@he,@cl,@ce)";
                    using MySqlCommand eatCmd = new MySqlCommand(eatSql, conn, tx);
                    eatCmd.Parameters.AddWithValue("@id", UserID);
                    eatCmd.Parameters.AddWithValue("@wl", wLv);
                    eatCmd.Parameters.AddWithValue("@we", wExp);
                    eatCmd.Parameters.AddWithValue("@hl", hLv);
                    eatCmd.Parameters.AddWithValue("@he", hExp);
                    eatCmd.Parameters.AddWithValue("@cl", cLv);
                    eatCmd.Parameters.AddWithValue("@ce", cExp);
                    eatCmd.ExecuteNonQuery();
                }

                // Custom Admin Stat Boost in Sys_User_Rank (NewTitleID = -1)
                bool hasBuff = BonusAttack != 0 || BonusDefence != 0 || BonusAgility != 0 || BonusLuck != 0 || BonusHP != 0 || BonusGuard != 0;
                using (MySqlCommand delOld = new MySqlCommand("DELETE FROM `Sys_User_Rank` WHERE `UserID` = @id AND `NewTitleID` = -1", conn, tx))
                {
                    delOld.Parameters.AddWithValue("@id", UserID);
                    delOld.ExecuteNonQuery();
                }
                if (hasBuff)
                {
                    using MySqlCommand insBuff = new MySqlCommand(@"
                        INSERT INTO `Sys_User_Rank`
                            (`UserID`, `UserRank`, `Name`, `NewTitleID`, `Attack`, `Defence`, `Agility`, `Luck`, `HP`, `Damage`, `Guard`, `BeginDate`, `EndDate`, `Validate`, `IsExit`)
                        VALUES
                            (@id, 'ADMIN_BUFF', 'Admin Buff', -1, @att, @def, @agi, @luk, @hp, 0, @guard, NOW(), DATE_ADD(NOW(), INTERVAL 50 YEAR), 0, 1)", conn, tx);
                    insBuff.Parameters.AddWithValue("@id", UserID);
                    insBuff.Parameters.AddWithValue("@att", BonusAttack);
                    insBuff.Parameters.AddWithValue("@def", BonusDefence);
                    insBuff.Parameters.AddWithValue("@agi", BonusAgility);
                    insBuff.Parameters.AddWithValue("@luk", BonusLuck);
                    insBuff.Parameters.AddWithValue("@hp", BonusHP);
                    insBuff.Parameters.AddWithValue("@guard", BonusGuard);
                    insBuff.ExecuteNonQuery();
                }

                tx.Commit();
            }

            bool synced = TryCenterReload("player:stats:" + UserID);
            log.InfoFormat("Admin updated character {0} ({1}); liveSynced={2}", cleanNick, UserID, synced);
            return new
            {
                Saved = true,
                LiveSynced = synced,
                Message = synced
                    ? "Đã lưu & đồng bộ trực tiếp vào nhân vật đang Online!"
                    : "Đã lưu vào cơ sở dữ liệu (sẽ áp dụng ngay khi nhân vật vào game).",
            };
        }

        public static object QuickPresetPlayer(int UserID, string Preset)
        {
            string p = (Preset ?? "").Trim().ToLowerInvariant();
            string label;
            using (MySqlConnection conn = OpenPlayerDb())
            {
                using MySqlTransaction tx = conn.BeginTransaction();
                switch (p)
                {
                    case "max_level":
                        int maxGp = LookupLevelGp(60);
                        Exec(conn, tx, "UPDATE `Sys_Users_Detail` SET `Grade` = 60, `GP` = @gp WHERE `UserID` = @id", ("@gp", maxGp), ("@id", UserID));
                        label = "Đã nâng nhân vật lên Cấp 60 tối đa.";
                        break;
                    case "max_texp":
                        // > 1280550 unlocks level 70 bonus in ExerciseMgr.GetExercise
                        Exec(conn, tx, @"
                            INSERT INTO `Sys_Users_Texp` (`UserID`, `attTexpExp`, `defTexpExp`, `spdTexpExp`, `lukTexpExp`, `hpTexpExp`, `texpCount`, `texpTaskDate`)
                            VALUES (@id, 1280555, 1280555, 1280555, 1280555, 1280555, 0, NOW())
                            ON DUPLICATE KEY UPDATE `attTexpExp`=1280555, `defTexpExp`=1280555, `spdTexpExp`=1280555, `lukTexpExp`=1280555, `hpTexpExp`=1280555, `texpCount`=0",
                            ("@id", UserID));
                        label = "Đã Max Tu Luyện cấp 70 cho cả 5 dòng & reset lượt tu luyện.";
                        break;
                    case "max_totem":
                        Exec(conn, tx, "UPDATE `Sys_Users_Detail` SET `totemId` = 10350 WHERE `UserID` = @id", ("@id", UserID));
                        label = "Đã mở Max Vật Tổ 5 tầng 5 sao (ID 10350).";
                        break;
                    case "max_pet_evo":
                        int maxEvoExp = LookupEvolutionExp(70);
                        int maxMoeExp = LookupMoeExp(50);
                        Exec(conn, tx, "UPDATE `Sys_Users_Detail` SET `evolutionGrade` = 70, `evolutionExp` = @exp WHERE `UserID` = @id",
                            ("@exp", maxEvoExp), ("@id", UserID));
                        Exec(conn, tx, "DELETE FROM `Sys_Eat_Pets` WHERE `UserID` = @id", ("@id", UserID));
                        Exec(conn, tx, "INSERT INTO `Sys_Eat_Pets` (`UserID`,`weaponLevel`,`weaponExp`,`hatLevel`,`hatExp`,`clothesLevel`,`clothesExp`) VALUES (@id,50,@m,50,@m,50,@m)",
                            ("@id", UserID), ("@m", maxMoeExp));
                        label = "Đã Max Tiến hóa Pet (cấp 70) & Max Manh hóa Vũ khí/Nón/Áo (cấp 50).";
                        break;
                    case "max_vip":
                        Exec(conn, tx, @"
                            INSERT INTO `Sys_VIP_Info` (`UserID`, `typeVIP`, `VIPLevel`, `VIPExp`, `VIPExpireDay`, `LastVIPPackTime`, `VIPLastdate`)
                            VALUES (@id, 2, 12, 2000000, DATE_ADD(NOW(), INTERVAL 10 YEAR), NOW(), NOW())
                            ON DUPLICATE KEY UPDATE `typeVIP`=2, `VIPLevel`=12, `VIPExp`=2000000, `VIPExpireDay`=DATE_ADD(NOW(), INTERVAL 10 YEAR)",
                            ("@id", UserID));
                        label = "Đã kích hoạt VIP 12 thời hạn 10 năm.";
                        break;
                    case "rich_pack":
                        Exec(conn, tx, @"
                            UPDATE `Sys_Users_Detail`
                            SET `Money` = LEAST(999999999, `Money` + 9999999),
                                `Gold` = LEAST(999999999, `Gold` + 9999999),
                                `GiftToken` = LEAST(999999999, `GiftToken` + 9999999),
                                `myHonor` = LEAST(999999999, `myHonor` + 500000),
                                `Offer` = LEAST(999999999, `Offer` + 500000)
                            WHERE `UserID` = @id", ("@id", UserID));
                        label = "Đã cộng gói tài phú (+9,999,999 Xu/Vàng/Lễ kim & +500,000 Vinh dự/Công trạng).";
                        break;
                    case "unlock_pve":
                        Exec(conn, tx, "UPDATE `Sys_Users_Detail` SET `PvePermission` = 'FFFFFFFFFFFFFFFFFFFFFFFFFFFFFF', `FightLabPermission` = '33333333333' WHERE `UserID` = @id",
                            ("@id", UserID));
                        label = "Đã mở khóa toàn bộ ải Phó bản PVE & Phòng tập.";
                        break;
                    case "clear_pass2":
                        Exec(conn, tx, "UPDATE `Sys_Users_Detail` SET `PasswordTwo` = NULL WHERE `UserID` = @id", ("@id", UserID));
                        label = "Đã xóa mật khẩu rương cấp 2.";
                        break;
                    case "reset_custom_buff":
                        Exec(conn, tx, "DELETE FROM `Sys_User_Rank` WHERE `UserID` = @id AND `NewTitleID` = -1", ("@id", UserID));
                        label = "Đã xóa toàn bộ Buff chỉ số Admin tùy chỉnh.";
                        break;
                    default:
                        return new { Saved = false, Message = "Preset không hợp lệ: " + Preset };
                }
                tx.Commit();
            }

            bool synced = TryCenterReload("player:stats:" + UserID);
            log.InfoFormat("Admin applied preset '{0}' to UserID {1}; liveSynced={2}", p, UserID, synced);
            return new { Saved = true, LiveSynced = synced, Message = label + (synced ? " (Đã đồng bộ trực tiếp!)" : "") };
        }

        public static object SavePlayerItem(
            int UserID, int ItemID, int Count, int StrengthenLevel,
            int AttackCompose, int DefendCompose, int AgilityCompose, int LuckCompose,
            bool IsBinds, int ValidDate, bool IsGold, int GoldValidDate)
        {
            using (MySqlConnection conn = OpenPlayerDb())
            {
                using MySqlCommand cmd = new MySqlCommand(@"
                    UPDATE `Sys_Users_Goods`
                    SET `Count` = @cnt, `StrengthenLevel` = @str,
                        `AttackCompose` = @att, `DefendCompose` = @def, `AgilityCompose` = @agi, `LuckCompose` = @luk,
                        `IsBinds` = @bind, `ValidDate` = @valid,
                        `isGold` = @gold, `goldValidDate` = @gvalid, `goldBeginTime` = NOW()
                    WHERE `ItemID` = @itemId AND `UserID` = @uid AND `IsExist` = 1", conn);
                int effectiveGoldDays = IsGold ? (GoldValidDate > 0 ? GoldValidDate : 3650) : 0;
                cmd.Parameters.AddWithValue("@cnt", Math.Max(1, Count));
                cmd.Parameters.AddWithValue("@str", Math.Clamp(StrengthenLevel, 0, 15));
                cmd.Parameters.AddWithValue("@att", Math.Max(0, AttackCompose));
                cmd.Parameters.AddWithValue("@def", Math.Max(0, DefendCompose));
                cmd.Parameters.AddWithValue("@agi", Math.Max(0, AgilityCompose));
                cmd.Parameters.AddWithValue("@luk", Math.Max(0, LuckCompose));
                cmd.Parameters.AddWithValue("@bind", IsBinds ? 1 : 0);
                cmd.Parameters.AddWithValue("@valid", Math.Max(0, ValidDate));
                cmd.Parameters.AddWithValue("@gold", IsGold ? 1 : 0);
                cmd.Parameters.AddWithValue("@gvalid", effectiveGoldDays);
                cmd.Parameters.AddWithValue("@itemId", ItemID);
                cmd.Parameters.AddWithValue("@uid", UserID);
                if (cmd.ExecuteNonQuery() == 0)
                {
                    return new { Saved = false, Message = "Không tìm thấy vật phẩm cần sửa." };
                }
            }
            bool synced = TryCenterReload("player:items:" + UserID);
            return new { Saved = true, LiveSynced = synced, Message = "Đã cập nhật vật phẩm" + (synced ? " & đồng bộ trực tiếp!" : "!") };
        }

        public static object DeletePlayerItem(int UserID, int ItemID)
        {
            using (MySqlConnection conn = OpenPlayerDb())
            {
                using MySqlCommand cmd = new MySqlCommand(
                    "UPDATE `Sys_Users_Goods` SET `IsExist` = 0, `RemoveDate` = NOW(), `RemoveType` = 1 WHERE `ItemID` = @itemId AND `UserID` = @uid", conn);
                cmd.Parameters.AddWithValue("@itemId", ItemID);
                cmd.Parameters.AddWithValue("@uid", UserID);
                if (cmd.ExecuteNonQuery() == 0)
                {
                    return new { Saved = false, Message = "Không tìm thấy vật phẩm." };
                }
            }
            bool synced = TryCenterReload("player:items:" + UserID);
            return new { Saved = true, LiveSynced = synced, Message = "Đã xóa vật phẩm khỏi túi." };
        }

        public static object MaxEquippedItems(int UserID, int StrengthenLevel, int ComposeValue, bool MakeGold, bool MakePermanent)
        {
            int str = Math.Clamp(StrengthenLevel, 0, 15);
            int comp = Math.Max(0, ComposeValue);
            int updated = 0;

            using (MySqlConnection conn = OpenPlayerDb())
            {
                List<(int ItemId, int TemplateId)> equipped = new List<(int, int)>();
                using (MySqlCommand sel = new MySqlCommand(
                    "SELECT `ItemID`, `TemplateID` FROM `Sys_Users_Goods` WHERE `UserID` = @uid AND `BagType` = 0 AND `Place` >= 0 AND `Place` < 31 AND `IsExist` = 1", conn))
                {
                    sel.Parameters.AddWithValue("@uid", UserID);
                    using MySqlDataReader r = sel.ExecuteReader();
                    while (r.Read())
                    {
                        equipped.Add((r.GetInt32(0), r.GetInt32(1)));
                    }
                }

                using MySqlTransaction tx = conn.BeginTransaction();
                foreach (var (itemId, tplId) in equipped)
                {
                    ItemTemplateInfo tpl = ItemMgr.FindItemTemplate(tplId);
                    bool canStr = tpl == null || tpl.CanStrengthen;
                    bool canComp = tpl == null || tpl.CanCompose;
                    using MySqlCommand upd = new MySqlCommand(@"
                        UPDATE `Sys_Users_Goods`
                        SET `StrengthenLevel` = CASE WHEN @canStr = 1 THEN @str ELSE `StrengthenLevel` END,
                            `AttackCompose` = CASE WHEN @canComp = 1 THEN @comp ELSE `AttackCompose` END,
                            `DefendCompose` = CASE WHEN @canComp = 1 THEN @comp ELSE `DefendCompose` END,
                            `AgilityCompose` = CASE WHEN @canComp = 1 THEN @comp ELSE `AgilityCompose` END,
                            `LuckCompose` = CASE WHEN @canComp = 1 THEN @comp ELSE `LuckCompose` END,
                            `ValidDate` = CASE WHEN @perm = 1 THEN 0 ELSE `ValidDate` END,
                            `isGold` = CASE WHEN @gold = 1 AND @canStr = 1 THEN 1 ELSE `isGold` END,
                            `goldValidDate` = CASE WHEN @gold = 1 AND @canStr = 1 THEN 3650 ELSE `goldValidDate` END,
                            `goldBeginTime` = CASE WHEN @gold = 1 AND @canStr = 1 THEN NOW() ELSE `goldBeginTime` END
                        WHERE `ItemID` = @itemId", conn, tx);
                    upd.Parameters.AddWithValue("@canStr", canStr ? 1 : 0);
                    upd.Parameters.AddWithValue("@canComp", canComp ? 1 : 0);
                    upd.Parameters.AddWithValue("@str", str);
                    upd.Parameters.AddWithValue("@comp", comp);
                    upd.Parameters.AddWithValue("@perm", MakePermanent ? 1 : 0);
                    upd.Parameters.AddWithValue("@gold", MakeGold ? 1 : 0);
                    upd.Parameters.AddWithValue("@itemId", itemId);
                    updated += upd.ExecuteNonQuery();
                }
                tx.Commit();
            }

            bool synced = TryCenterReload("player:items:" + UserID);
            return new
            {
                Saved = true,
                LiveSynced = synced,
                Message = "Đã nâng cấp " + updated + " trang bị đang mặc" + (synced ? " & đồng bộ trực tiếp!" : "!"),
            };
        }

        public static object SavePlayerPet(
            int UserID, int PetID, string Name, int Level, int Hunger, int Star,
            int Attack, int Defence, int Agility, int Luck, int Blood,
            int AttackGrow, int DefenceGrow, int AgilityGrow, int LuckGrow, int BloodGrow)
        {
            int lv = Math.Clamp(Level, 1, 70);
            int gp = LookupPetGp(lv);
            using (MySqlConnection conn = OpenPlayerDb())
            {
                using MySqlCommand cmd = new MySqlCommand(@"
                    UPDATE `Sys_Users_Pet`
                    SET `Name` = @name, `Level` = @lv, `GP` = @gp, `Hunger` = @hunger, `PetHappyStar` = @star,
                        `Attack` = @att, `Defence` = @def, `Agility` = @agi, `Luck` = @luk, `Blood` = @hp,
                        `AttackGrow` = @attG, `DefenceGrow` = @defG, `AgilityGrow` = @agiG, `LuckGrow` = @lukG, `BloodGrow` = @hpG
                    WHERE `ID` = @pid AND `UserID` = @uid AND `IsExit` = 1", conn);
                cmd.Parameters.AddWithValue("@name", string.IsNullOrWhiteSpace(Name) ? "Pet" : Name.Trim());
                cmd.Parameters.AddWithValue("@lv", lv);
                cmd.Parameters.AddWithValue("@gp", gp);
                cmd.Parameters.AddWithValue("@hunger", Math.Clamp(Hunger, 0, 10000));
                cmd.Parameters.AddWithValue("@star", Math.Clamp(Star, 1, 5));
                cmd.Parameters.AddWithValue("@att", Math.Max(0, Attack));
                cmd.Parameters.AddWithValue("@def", Math.Max(0, Defence));
                cmd.Parameters.AddWithValue("@agi", Math.Max(0, Agility));
                cmd.Parameters.AddWithValue("@luk", Math.Max(0, Luck));
                cmd.Parameters.AddWithValue("@hp", Math.Max(0, Blood));
                cmd.Parameters.AddWithValue("@attG", Math.Max(0, AttackGrow));
                cmd.Parameters.AddWithValue("@defG", Math.Max(0, DefenceGrow));
                cmd.Parameters.AddWithValue("@agiG", Math.Max(0, AgilityGrow));
                cmd.Parameters.AddWithValue("@lukG", Math.Max(0, LuckGrow));
                cmd.Parameters.AddWithValue("@hpG", Math.Max(0, BloodGrow));
                cmd.Parameters.AddWithValue("@pid", PetID);
                cmd.Parameters.AddWithValue("@uid", UserID);
                if (cmd.ExecuteNonQuery() == 0)
                {
                    return new { Saved = false, Message = "Không tìm thấy thú cưng." };
                }
            }
            bool synced = TryCenterReload("player:pets:" + UserID);
            return new { Saved = true, LiveSynced = synced, Message = "Đã cập nhật thú cưng" + (synced ? " & đồng bộ trực tiếp!" : "!") };
        }

        public static object AccountAction(int UserID, string Action, string Value, int Days)
        {
            string act = (Action ?? "").Trim().ToLowerInvariant();
            if (act == "kick")
            {
                bool ok = false;
                try
                {
                    using CenterServiceClient center = new CenterServiceClient();
                    ok = center.KitoffUser(UserID, string.IsNullOrWhiteSpace(Value) ? "Quản trị viên ngắt kết nối." : Value.Trim());
                }
                catch (Exception ex)
                {
                    return new { Saved = false, Message = "Không kết nối được máy chủ trung tâm: " + ex.Message };
                }
                return new { Saved = ok, Message = ok ? "Đã gửi lệnh kick nhân vật khỏi game." : "Kick thất bại." };
            }

            if (act == "ban")
            {
                int banDays = Days <= 0 ? 3650 : Days;
                string reason = string.IsNullOrWhiteSpace(Value) ? "Vi phạm quy định máy chủ" : Value.Trim();
                using (MySqlConnection conn = OpenPlayerDb())
                {
                    using MySqlCommand cmd = new MySqlCommand(
                        "UPDATE `Sys_Users_Detail` SET `ForbidDate` = DATE_ADD(NOW(), INTERVAL @days DAY), `ForbidReason` = @reason, `IsExist` = 0 WHERE `UserID` = @id", conn);
                    cmd.Parameters.AddWithValue("@days", banDays);
                    cmd.Parameters.AddWithValue("@reason", reason);
                    cmd.Parameters.AddWithValue("@id", UserID);
                    cmd.ExecuteNonQuery();
                }
                try
                {
                    using CenterServiceClient center = new CenterServiceClient();
                    center.KitoffUser(UserID, "Tài khoản đã bị khóa: " + reason);
                }
                catch { }
                return new { Saved = true, Message = "Đã khóa tài khoản " + banDays + " ngày & ngắt kết nối khỏi game." };
            }

            if (act == "unban")
            {
                using (MySqlConnection conn = OpenPlayerDb())
                {
                    using MySqlCommand cmd = new MySqlCommand(
                        "UPDATE `Sys_Users_Detail` SET `ForbidDate` = DATE_SUB(NOW(), INTERVAL 1 DAY), `ForbidReason` = '', `IsExist` = 1 WHERE `UserID` = @id", conn);
                    cmd.Parameters.AddWithValue("@id", UserID);
                    cmd.ExecuteNonQuery();
                }
                return new { Saved = true, Message = "Đã mở khóa tài khoản." };
            }

            if (act == "reset_password")
            {
                string newPass = Value ?? "";
                if (newPass.Length < 3)
                {
                    return new { Saved = false, Message = "Mật khẩu mới phải có ít nhất 3 ký tự." };
                }
                string userName;
                using (MySqlConnection conn = OpenPlayerDb())
                {
                    using MySqlCommand cmd = new MySqlCommand("SELECT `UserName` FROM `Sys_Users_Detail` WHERE `UserID` = @id LIMIT 1", conn);
                    cmd.Parameters.AddWithValue("@id", UserID);
                    userName = cmd.ExecuteScalar()?.ToString();
                }
                if (string.IsNullOrEmpty(userName))
                {
                    return new { Saved = false, Message = "Không tìm thấy tài khoản tương ứng." };
                }
                string md5 = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(newPass))).ToLowerInvariant();
                int rows;
                using (MySqlConnection memConn = OpenMemberDb())
                {
                    using MySqlCommand cmd = new MySqlCommand(@"
                        UPDATE `Mem_UserInfo` b
                        INNER JOIN `Mem_Users` a ON a.`ApplicationId` = b.`ApplicationId` AND a.`UserId` = b.`UserId`
                        SET b.`Password` = @pwd, b.`LastPasswordChangeDate` = NOW(), b.`IsLockedOut` = 0
                        WHERE a.`UserName` = @uname", memConn);
                    cmd.Parameters.AddWithValue("@pwd", md5);
                    cmd.Parameters.AddWithValue("@uname", userName);
                    rows = cmd.ExecuteNonQuery();
                }
                return rows > 0
                    ? new { Saved = true, Message = "Đã đổi mật khẩu đăng nhập cho tài khoản '" + userName + "'." }
                    : new { Saved = false, Message = "Không tìm thấy tài khoản '" + userName + "' trong Db_Membership." };
            }

            return new { Saved = false, Message = "Thao tác không hợp lệ." };
        }

        public static object SearchItemCatalog(string Query, int CategoryID, int Page, int PageSize)
        {
            string q = (Query ?? "").Trim();
            int page = Math.Max(1, Page);
            int size = Math.Clamp(PageSize <= 0 ? 24 : PageSize, 6, 96);
            int offset = (page - 1) * size;

            StringBuilder where = new StringBuilder("WHERE `IsExist` = 1 AND `TemplateID` NOT IN (-100, -200, -300, 10200)");
            if (CategoryID > 0)
            {
                where.Append(" AND `CategoryID` = @cat");
            }
            bool hasId = int.TryParse(q, out int tplId);
            if (q.Length > 0)
            {
                where.Append(hasId
                    ? " AND (`TemplateID` = @id OR `Name` LIKE @like OR `Description` LIKE @like)"
                    : " AND (`Name` LIKE @like OR `Description` LIKE @like)");
            }

            using MySqlConnection conn = OpenGameDb();
            int total;
            using (MySqlCommand countCmd = new MySqlCommand("SELECT COUNT(*) FROM `Shop_Goods` " + where, conn))
            {
                if (CategoryID > 0) countCmd.Parameters.AddWithValue("@cat", CategoryID);
                if (q.Length > 0)
                {
                    countCmd.Parameters.AddWithValue("@like", "%" + q + "%");
                    if (hasId) countCmd.Parameters.AddWithValue("@id", tplId);
                }
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            List<object> items = new List<object>();
            using (MySqlCommand cmd = new MySqlCommand(@"
                SELECT `TemplateID`, `Name`, `CategoryID`, `Pic`, `NeedSex`, `MaxCount`, `CanStrengthen`, `CanCompose`,
                       `Attack`, `Defence`, `Agility`, `Luck`, `Level`, `Description`
                FROM `Shop_Goods`
                " + where + @"
                ORDER BY `TemplateID` ASC
                LIMIT @limit OFFSET @offset", conn))
            {
                if (CategoryID > 0) cmd.Parameters.AddWithValue("@cat", CategoryID);
                if (q.Length > 0)
                {
                    cmd.Parameters.AddWithValue("@like", "%" + q + "%");
                    if (hasId) cmd.Parameters.AddWithValue("@id", tplId);
                }
                cmd.Parameters.AddWithValue("@limit", size);
                cmd.Parameters.AddWithValue("@offset", offset);

                using MySqlDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    int id = r.GetInt32("TemplateID");
                    ItemTemplateInfo tpl = ItemMgr.FindItemTemplate(id) ?? new ItemTemplateInfo
                    {
                        TemplateID = id,
                        CategoryID = r.GetInt32("CategoryID"),
                        Pic = r["Pic"]?.ToString() ?? "",
                        NeedSex = r.GetInt32("NeedSex"),
                    };
                    items.Add(new
                    {
                        TemplateID = id,
                        Name = r["Name"]?.ToString() ?? "",
                        CategoryID = r.GetInt32("CategoryID"),
                        Icon = ItemHtml.IconUrl(tpl),
                        MaxCount = r.GetInt32("MaxCount"),
                        CanStrengthen = Convert.ToBoolean(r["CanStrengthen"]),
                        CanCompose = Convert.ToBoolean(r["CanCompose"]),
                        Attack = r.GetInt32("Attack"),
                        Defence = r.GetInt32("Defence"),
                        Agility = r.GetInt32("Agility"),
                        Luck = r.GetInt32("Luck"),
                        Description = r["Description"]?.ToString() ?? "",
                    });
                }
            }

            return new { Total = total, Page = page, PageSize = size, Items = items };
        }

        public static object ServerBroadcast(string Message)
        {
            string msg = (Message ?? "").Trim();
            if (msg.Length == 0)
            {
                return new { Sent = false, Message = "Nội dung thông báo không được để trống." };
            }
            try
            {
                using CenterServiceClient center = new CenterServiceClient();
                bool ok = center.SystemNotice(msg);
                return new { Sent = ok, Message = ok ? "Đã phát thông báo toàn máy chủ!" : "Gửi thông báo thất bại." };
            }
            catch (Exception ex)
            {
                return new { Sent = false, Message = "Không kết nối được máy chủ trung tâm: " + ex.Message };
            }
        }

        public static object ReloadServerData(string ReloadType)
        {
            if (!Enum.TryParse<eReloadType>(ReloadType, ignoreCase: true, out eReloadType parsed)
                || parsed == eReloadType.admin_player)
            {
                return new { Reloaded = false, Message = "Loại dữ liệu reload không hợp lệ." };
            }
            if (parsed == eReloadType.item)
            {
                ItemMgr.ReLoad();
            }
            bool ok = TryCenterReload(parsed.ToString());
            return new
            {
                Reloaded = ok,
                Message = ok
                    ? "Đã reload '" + parsed + "' trên toàn bộ máy chủ đang chạy!"
                    : "Không kết nối được máy chủ trung tâm để reload '" + parsed + "'.",
            };
        }

        private static void Exec(MySqlConnection conn, MySqlTransaction tx, string sql, params (string Name, object Value)[] parameters)
        {
            using MySqlCommand cmd = new MySqlCommand(sql, conn, tx);
            foreach (var (name, val) in parameters)
            {
                cmd.Parameters.AddWithValue(name, val);
            }
            cmd.ExecuteNonQuery();
        }
    }
}
