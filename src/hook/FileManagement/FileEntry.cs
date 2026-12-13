using System;
using UnityEngine;
using System.Collections.Generic;
using System.IO;

namespace VPB
{
	public abstract class FileEntry
	{
		public virtual string Uid { get; protected set; }

		string m_UidLowerInvariant;
		public string UidLowerInvariant
		{
			get
			{
				if (m_UidLowerInvariant == null)
				{
					m_UidLowerInvariant = this.Uid.ToLowerInvariant();
				}
				return m_UidLowerInvariant;
			}
		}
		public virtual string Path { get; protected set; }
		public virtual string Name { get; protected set; }
		public virtual bool Exists { get; protected set; }
		public virtual DateTime LastWriteTime { get; protected set; }
		public virtual long Size { get; protected set; }

		public FileEntry()
		{
		}

		public FileEntry(string path)
		{
			if (path == null)
			{
				throw new Exception("Null path in FileEntry constructor");
			}
			Path = path.Replace('\\', '/');
			Uid = Path;
			Name = VamPathFastPaths.StripThroughLastSlash(Path);
		}

		public override string ToString()
		{
			return Path;
		}

		public abstract FileEntryStream OpenStream();

		public abstract FileEntryStreamReader OpenStreamReader();

		public virtual bool HasFlagFile(string flagName)
		{
			return false;
		}

		public virtual void SetFlagFile(string flagName, bool b)
		{
		}

		public virtual bool IsInstalled()
		{
			return false;
		}

		public virtual bool IsAutoInstall()
        {
			return false;
        }
        public virtual bool SetAutoInstall(bool b)
        {
			return false;
        }

        public virtual bool IsHidden()
		{
			return false;
		}

		public virtual void SetHidden(bool b)
		{
		}

		protected static HashSet<string> s_AutoInstallLookup;
		public static HashSet<string> AutoInstallLookup
		{
            get
            {
				if (s_AutoInstallLookup == null)
				{
					GlobalInfo.EnsurePluginDataInitialized();
					s_AutoInstallLookup = new HashSet<string>();
					if (File.Exists(GlobalInfo.AutoInstallPath))
					{
						string txt = File.ReadAllText(GlobalInfo.AutoInstallPath);
						var favorites = JsonUtility.FromJson<SerializableNames>(txt);
					if (favorites != null && favorites.names != null)
					{
						foreach (var item in favorites.names)
							{
								s_AutoInstallLookup.Add(item);
							}
						}
					}
				}

				return s_AutoInstallLookup;
			}
        }

		public void SetAutoInstallInternal(string key,bool b)
		{
			SetAutoInstallKey(key, b);
		}

		/// <summary>Adds or removes one key in AutoInstall.txt; needs no entry, so a gone file's key can be cleared.</summary>
		public static void SetAutoInstallKey(string key, bool b)
		{
			if (b)
			{
				AutoInstallLookup.Add(key);
			}
			else
			{
				AutoInstallLookup.Remove(key);
			}

			GlobalInfo.EnsurePluginDataInitialized();

			SerializableNames sf = new SerializableNames();
			var list = new List<string>();
			foreach (var item in AutoInstallLookup)
			{
				list.Add(item);
			}
			sf.names = list.ToArray();
			File.WriteAllText(GlobalInfo.AutoInstallPath, JsonUtility.ToJson(sf));
		}

		/// <summary>Call after mutating <see cref="Uid"/> so <see cref="UidLowerInvariant"/> recomputes.</summary>
		protected void InvalidateUidLowerInvariantCache()
		{
			m_UidLowerInvariant = null;
		}
	}
}
