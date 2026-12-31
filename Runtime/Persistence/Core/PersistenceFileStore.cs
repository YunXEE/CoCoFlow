using System;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

// 存档系统通过这里解析槽位路径、读写文档并管理替换文件时的备份，编辑器也用它查询现有存档。
namespace CoCoFlow.Persistence
{
    public static class PersistenceFileStore
    {
        public static string SaveDirectoryOverride { get; set; }

        #region Public API

        public static string GetSaveDirectory()
        {
            string path = ResolveSaveDirectory();

            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            return path;
        }

        public static string GetSaveFilePath(int slotIndex)
        {
            return Path.Combine(GetSaveDirectory(), GetSaveFileName(slotIndex));
        }

        internal static string GetSaveFileName(int slotIndex) => $"savegame_slot_{slotIndex}.json";

        public static void WriteDocument(int slotIndex, PersistenceSaveDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));

            string targetPath = GetSaveFilePath(slotIndex);
            string tempPath = targetPath + ".tmp";
            string json = JsonConvert.SerializeObject(document, Formatting.Indented);

            File.WriteAllText(tempPath, json);
            ReplaceSaveFile(tempPath, targetPath);
#if UNITY_EDITOR
            if (PersistenceHost.ActiveHost != null && PersistenceHost.ActiveHost.UsesDebugDirectory)
                UnityEditor.AssetDatabase.Refresh();
#endif
        }

        public static bool TryReadDocument(int slotIndex, out PersistenceSaveDocument document)
        {
            document = null;
            string path = GetSaveFilePath(slotIndex);
            if (!File.Exists(path))
            {
                string backupPath = GetBackupFilePath(path);
                if (!File.Exists(backupPath)) return false;

                path = backupPath;
            }

            string json = File.ReadAllText(path);
            document = JsonConvert.DeserializeObject<PersistenceSaveDocument>(json);
            document = PersistenceSaveDocument.MigrateToCurrentSchema(document);
            return document != null;
        }

        public static int DeleteSaveFiles()
        {
            string directory = GetSaveDirectory();
            if (!Directory.Exists(directory)) return 0;

            int deleted = 0;
            foreach (string file in Directory.GetFiles(directory, "savegame_slot_*.json"))
            {
                File.Delete(file);
                deleted++;
            }

            foreach (string file in Directory.GetFiles(directory, "savegame_slot_*.json.tmp"))
            {
                File.Delete(file);
            }

            foreach (string file in Directory.GetFiles(directory, "savegame_slot_*.json.bak"))
            {
                File.Delete(file);
            }

            return deleted;
        }

        #endregion

        #region Internal Logic

#if UNITY_EDITOR
        /// <summary>
        /// Reads an already existing save document without creating its parent
        /// directory. This is the read-only entry used by Editor diagnostics.
        /// </summary>
        internal static bool TryReadExistingDocument(
            int slotIndex,
            out PersistenceSaveDocument document)
        {
            document = null;
            string directory = ResolveSaveDirectory();
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return false;
            }

            string path = Path.Combine(
                directory,
                $"savegame_slot_{slotIndex}.json");
            if (!File.Exists(path))
            {
                string backupPath = GetBackupFilePath(path);
                if (!File.Exists(backupPath))
                {
                    return false;
                }

                path = backupPath;
            }

            string json = File.ReadAllText(path);
            document = JsonConvert.DeserializeObject<PersistenceSaveDocument>(json);
            document = PersistenceSaveDocument.MigrateToCurrentSchema(document);
            return document != null;
        }
#endif

        internal static string ResolveSaveDirectory() =>
            !string.IsNullOrEmpty(SaveDirectoryOverride)
                ? SaveDirectoryOverride
                : Application.persistentDataPath;

        private static string GetBackupFilePath(string targetPath)
        {
            return targetPath + ".bak";
        }

        private static void ReplaceSaveFile(string tempPath, string targetPath)
        {
            if (!File.Exists(targetPath))
            {
                File.Move(tempPath, targetPath);
                return;
            }

            string backupPath = GetBackupFilePath(targetPath);
            DeleteBackupFile(backupPath);

            try
            {
                File.Replace(tempPath, targetPath, backupPath, true);
                DeleteBackupFile(backupPath);
            }
            catch (NotSupportedException)
            {
                ReplaceSaveFileWithBackup(tempPath, targetPath, backupPath);
            }
            catch (NotImplementedException)
            {
                ReplaceSaveFileWithBackup(tempPath, targetPath, backupPath);
            }
        }

        private static void ReplaceSaveFileWithBackup(
            string tempPath,
            string targetPath,
            string backupPath)
        {
            DeleteBackupFile(backupPath);
            File.Move(targetPath, backupPath);

            try
            {
                File.Move(tempPath, targetPath);
                DeleteBackupFile(backupPath);
            }
            catch
            {
                if (!File.Exists(targetPath) && File.Exists(backupPath))
                {
                    File.Move(backupPath, targetPath);
                }

                throw;
            }
        }

        private static void DeleteBackupFile(string backupPath)
        {
            if (File.Exists(backupPath))
            {
                File.Delete(backupPath);
            }
        }

        #endregion
    }
}
