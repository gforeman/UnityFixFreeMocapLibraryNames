using UnityEditor;
using UnityEngine;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

public class RenameAnimations
{
    // https://mocap.cs.cmu.edu/search.php?subjectnumber=%&motion=%

    // Expected JSON schema compatible with Unity's JsonUtility:
    // {
    //   "subjects": [
    //     {
    //       "subject": "1 (climb, swing, hang on playground equipment)",
    //       "motions": [
    //         { "motion": "1_1 playground - forward jumps, turn around" }
    //       ]
    //     }
    //   ]
    // }

    [Serializable]
    public class MocapData
    {
        public List<SubjectData> subjects = null;
    }

    [Serializable]
    public class SubjectData
    {
        public string subject = string.Empty;
        public List<string> motions = null;
    }

    private const string FOLDER_MOCAP_ANIMATIONS    = "mocap animations";
    private const string MOCAP_ANIMATIONS           = "mocap_data.json";    // Saved in folder ^^^

    private static readonly Regex REGEX_MOTION      = new(@"^(\d+)_(\d+)", RegexOptions.Compiled);
    private static readonly Regex REGEX_SUBJECT     = new(@"^(\d+)\s*\((.*)\)$", RegexOptions.Compiled);    // Check subject format, not just subject index
    private static readonly HashSet<char> INVALID_FILENAME_CHARS = new(Path.GetInvalidFileNameChars());

    /// <summary>
    /// Reads the mocap reference data (generated JSON file) and iterates through subjects to rename their corresponding assets in the Unity project
    /// </summary>
    [MenuItem("Tools/Rename Mocap Animations")]
    public static void ProcessMocapRenaming()
    {
        string animationsFolder = Path.Combine(Application.dataPath, FOLDER_MOCAP_ANIMATIONS);
        if (!Directory.Exists(animationsFolder))
        {
            Debug.LogError($"Could not find animations folder at '{animationsFolder}'");
            return;
        }

        if (!TryReadMotionCaptureReferenceData(out MocapData data))
        {
            return;
        }

        AssetDatabase.StartAssetEditing();

        try
        {
            foreach (SubjectData subjectData in data.subjects)
            {
                ProcessSubject(subjectData, animationsFolder);
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
            AssetDatabase.Refresh();

            Debug.Log("Mocap animation renaming completed successfully.");
        }
    }

    /// <summary>
    /// Processes a single subject's mocap data, renaming its FBX files and the subject folder
    /// </summary>
    /// <param name="subjectData">Data object containing the subject's name and motions</param>
    /// <param name="animationsFolder">Absolute path to the root mocap animations folder</param>
    private static void ProcessSubject(SubjectData subjectData, string animationsFolder)
    {
        if (!TryParseSubjectIndex(subjectData.subject, out string subjectIndex))
        {
            return;
        }

        string subjectFolderPath = Path.Combine(animationsFolder, subjectIndex);
        if (!Directory.Exists(subjectFolderPath))
        {
            Debug.LogWarning($"Subject folder '{subjectIndex}' does not exist in '{animationsFolder}'; skipping...");
            return;
        }

        Dictionary<string, string> fbxFileDict = new(StringComparer.OrdinalIgnoreCase);
        string[] fbxFiles = Directory.GetFiles(subjectFolderPath, "*.fbx");

        foreach (string fbxFile in fbxFiles)
        {
            fbxFileDict[Path.GetFileNameWithoutExtension(fbxFile)] = fbxFile;
        }

        foreach (string motion in subjectData.motions)
        {
            Match motionRefMatch = REGEX_MOTION.Match(motion);
            if (!motionRefMatch.Success)
            {
                Debug.LogWarning($"Could not parse motion reference from '{motion}'. Expected format 'X_Y ...'; skipping...");
                continue;
            }

            string paddedSubjectPart = motionRefMatch.Groups[1].Value.PadLeft(2, '0');
            string paddedMotionPart  = motionRefMatch.Groups[2].Value.PadLeft(2, '0');

            string expectedFbxFileNamePrefix = $"{paddedSubjectPart}_{paddedMotionPart}";

            if (fbxFileDict.TryGetValue(expectedFbxFileNamePrefix, out string foundFbxPath))
            {
                RenameAssetSafe(foundFbxPath, motion);
            }
            else
            {
                Debug.LogWarning($"No FBX file found for expected prefix '{expectedFbxFileNamePrefix}' (from motion '{motion}') in folder '{subjectFolderPath}'.");
            }
        }

        RenameAssetSafe(subjectFolderPath, subjectData.subject);
    }

    /// <summary>
    /// Sanitizes the requested new name and renames an asset using the Unity AssetDatabase
    /// </summary>
    /// <param name="absolutePath">Absolute path to the file or folder to be renamed</param>
    /// <param name="newName">Requested new name for the asset, before sanitization</param>
    private static void RenameAssetSafe(string absolutePath, string newName)
    {
        StringBuilder sanitizedNameBuilder = new(newName.Length);
        foreach (char c in newName)
        {
            sanitizedNameBuilder.Append(INVALID_FILENAME_CHARS.Contains(c) ? '_' : c);
        }

        string sanitizedName = sanitizedNameBuilder.ToString().Trim();
        string assetPath = FileUtil.GetProjectRelativePath(absolutePath);

        string renameError = AssetDatabase.RenameAsset(assetPath, sanitizedName);
        if (string.IsNullOrEmpty(renameError))
        {
            return;
        }

        Debug.LogError($"Failed to rename '{assetPath}' to '{sanitizedName}': {renameError}");
    }

    /// <summary>
    /// Attempts to read and deserialize the motion capture reference JSON data
    /// </summary>
    /// <param name="data">If successful, output parameter that will contain the deserialized data</param>
    /// <returns>TRUE: If the data was successfully read and parsed; otherwise, FALSE</returns>
    private static bool TryReadMotionCaptureReferenceData(out MocapData data)
    {
        string jsonPath = Path.Combine(Application.dataPath, FOLDER_MOCAP_ANIMATIONS, MOCAP_ANIMATIONS);
        if (!File.Exists(jsonPath))
        {
            Debug.LogError($"Could not find '{MOCAP_ANIMATIONS}' at '{jsonPath}'");

            data = null;
            return false;
        }

        string jsonContent = File.ReadAllText(jsonPath);
        data = JsonUtility.FromJson<MocapData>(jsonContent);

        if ((data == null) || (data.subjects == null))
        {
            Debug.LogError($"Failed to parse '{MOCAP_ANIMATIONS}'. Check that its format matches the expected schema.");
            return false;
        }

        if (data.subjects.Count == 0)
        {
            Debug.Log($"No subjects found in '{MOCAP_ANIMATIONS}'");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Attempts to parse the subject index from the subject description string
    /// </summary>
    /// <param name="subject">Raw subject string (e.g., "1 (description)")</param>
    /// <param name="subjectIndex">Output parameter that will contain the parsed, padded subject index</param>
    /// <returns>TRUE: if the subject index was successfully parsed; otherwise, FALSE</returns>
    private static bool TryParseSubjectIndex(string subject, out string subjectIndex)
    {
        Match match = REGEX_SUBJECT.Match(subject);
        if (match.Success)
        {
            subjectIndex = match.Groups[1].Value.PadLeft(2, '0');
            return true;
        }

        Debug.LogWarning($"Could not parse subject: '{subject}'. Expected format: 'Index (Description)'");

        subjectIndex = "";
        return false;
    }
}
