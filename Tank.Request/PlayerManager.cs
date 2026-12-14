using System;
using System.Data;
using System.Configuration;
using System.Collections.Generic;
using System.Threading;
using SqlDataProvider.Data;
using log4net;
using System.Reflection;

namespace Tank.Request
{
    public class PlayerManager
    {
        private static Dictionary<string, PlayerData> m_players = new Dictionary<string, PlayerData>(StringComparer.OrdinalIgnoreCase);

        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static object sys_obj = new object();

        private static Timer m_timer;

        private static int m_timeout = 30;   // 分钟

        private static string NormalizeName(string name)
        {
            return (name ?? string.Empty).Trim();
        }

        public static void Setup()
        {
            m_timeout = int.Parse(ConfigurationSettings.AppSettings["LoginSessionTimeOut"]);
            m_timer = new Timer(new TimerCallback(CheckTimerCallback), null, 0, 60 * 1000);
        }

        protected static bool CheckTimeOut(DateTime dt)
        {
            return (DateTime.Now - dt).TotalMinutes > m_timeout;
        }

        private static void CheckTimerCallback(object state)
        {
            lock (sys_obj)
            {
                List<string> list = new List<string>();
                foreach (PlayerData p in m_players.Values)
                {
                    if (CheckTimeOut(p.Date))
                    {
                        list.Add(p.Name);
                    }
                }
                foreach (string name in list)
                {
                    m_players.Remove(name);
                }
            }
        }

        public static void Add(string name, string pass)
        {
            name = NormalizeName(name);
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(pass))
            {
                return;
            }
            lock (sys_obj)
            {
                if (m_players.TryGetValue(name, out PlayerData existing))
                {
                    existing.Name = name;
                    existing.Pass = pass;
                    existing.Date = DateTime.Now;
                    existing.Count = 0;
                }
                else
                {
                    PlayerData data = new PlayerData
                    {
                        Name = name,
                        Pass = pass,
                        Date = DateTime.Now
                    };
                    m_players.Add(name, data);
                }
            }
        }

        public static bool Login(string name, string pass)
        {
            name = NormalizeName(name);
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(pass))
            {
                return false;
            }
            lock (sys_obj)
            {
                if (m_players.TryGetValue(name, out PlayerData p))
                {
                    return string.Equals(p.Pass, pass, StringComparison.OrdinalIgnoreCase) && !CheckTimeOut(p.Date);
                }
                return false;
            }
        }

        public static bool Update(string name, string pass)
        {
            name = NormalizeName(name);
            lock (sys_obj)
            {
                if (m_players.TryGetValue(name, out PlayerData p))
                {
                    p.Pass = pass;
                    p.Date = DateTime.Now;
                    p.Count++;
                    return true;
                }
            }
            return false;
        }

        public static bool Remove(string name)
        {
            name = NormalizeName(name);
            lock (sys_obj)
            {
                return m_players.Remove(name);
            }
        }

        public static bool GetByUserIsFirst(string name)
        {
            name = NormalizeName(name);
            lock (sys_obj)
            {
                if (m_players.TryGetValue(name, out PlayerData p))
                    return p.Count == 0;
            }
            return false;
        }

        class PlayerData
        {
            public string Name;
            public string Pass;
            public DateTime Date;
            public int Count;
        }


    }

}
