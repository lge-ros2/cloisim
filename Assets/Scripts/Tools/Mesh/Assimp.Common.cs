/*
 * Copyright (c) 2020 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Generic;
using System.IO;
using System;
using UnityEngine;
using SN = System.Numerics;

public static partial class MeshLoader
{
	// private static readonly Assimp.LogStream logstream = new Assimp.LogStream(
	// 	delegate (String msg, String userData)
	// 	{
	// 		Debug.Log(msg);
	// 	});

	private static Assimp.PostProcessSteps PostProcessFlags =
		// PreTransformVertices
		// LimitBoneWeights
		// FindInstances
		// FindDegenerates
		// FlipUVs
		// FlipWindingOrder
		// SplitByBoneCount
		// Debone
		// GlobalScale
		// Assimp.PostProcessSteps.OptimizeGraph | // --> occurs sub-mesh merged
		// Assimp.PostProcessSteps.GenerateSmoothNormals | // --> it may causes conflict with GenerateNormals
		Assimp.PostProcessSteps.OptimizeMeshes | // reduces draw calls by merging small meshes
		// Assimp.PostProcessSteps.FixInFacingNormals | // -> it may causes wrong face
		Assimp.PostProcessSteps.RemoveComponent |
		Assimp.PostProcessSteps.ImproveCacheLocality |
		// Assimp.PostProcessSteps.RemoveRedundantMaterials |
		Assimp.PostProcessSteps.ValidateDataStructure |
		Assimp.PostProcessSteps.SplitLargeMeshes |
		Assimp.PostProcessSteps.FindInvalidData |
		Assimp.PostProcessSteps.MakeLeftHanded |
		// Assimp.PostProcessSteps.CalculateTangentSpace | // => defined in Preset TargetRealTimeFast
		// Assimp.PostProcessSteps.GenerateNormals | // => defined in Preset TargetRealTimeFast
		// Assimp.PostProcessSteps.JoinIdenticalVertices | // => defined in Preset TargetRealTimeFast
		// Assimp.PostProcessSteps.Triangulate | // => defined in Preset TargetRealTimeFast
		// Assimp.PostProcessSteps.GenerateUVCoords | // => defined in Preset TargetRealTimeFast
		// Assimp.PostProcessSteps.SortByPrimitiveType; // => defined in Preset TargetRealTimeFast
		Assimp.PostProcessPreset.TargetRealTimeFast;

	private static List<string> MaterialSearchPaths = new List<string>()
		{
			"", "../", "../../", "../../../",
			"textures/",
			"../materials/", "../../materials/", "../../../materials/",
			"../materials/textures/", "../../materials/textures/", "../../../materials/textures/"
		};

	private static List<string> GetRootTexturePaths(in string parentPath)
	{
		var texturePaths = new List<string>(){};

		foreach (var matPath in MaterialSearchPaths)
		{
			texturePaths.Add(Path.Combine(parentPath, matPath));
		}

		return texturePaths;
	}

	struct MeshMaterial
	{
		public bool valid;
		public readonly int materialIndex;
		public readonly Mesh mesh;
		public Material material;

		public MeshMaterial(in Mesh mesh, in int materialIndex)
		{
			valid = true;
			this.materialIndex = materialIndex;
			this.mesh = mesh;
			material = null;
		}
	}

	class MeshMaterialList : List<MeshMaterial>
	{
		public void SetMaterials(in List<Material> materials)
		{
			// foreach (var meshMat in meshMatList)
			if (materials == null || materials.Count == 0)
			{
				return;
			}

			for (var i = 0; i < Count; i++)
			{
				var meshMat = this[i];
				if (meshMat.materialIndex >= 0 && meshMat.materialIndex < materials.Count)
				{
					meshMat.material = materials[meshMat.materialIndex];
				}
				this[i] = meshMat;
			}
		}
	}

	private static bool CheckFileSupport(in string fileExtension)
	{
		if (fileExtension ==  ".dae" ||
			fileExtension ==  ".obj" ||
			fileExtension ==  ".stl" ||
			fileExtension ==  ".fbx")
			return true;
		else
			return false;
	}

	private static bool ValidateMeshFile(in string filePath)
	{
		try
		{
			var fileInfo = new FileInfo(filePath);
			if (fileInfo.Length == 0)
			{
				Debug.LogError($"Mesh file is empty (0 bytes): {filePath}");
				return false;
			}

			using var stream = File.OpenRead(filePath);
			stream.ReadByte();
		}
		catch (Exception e)
		{
			Debug.LogError($"Cannot read mesh file: {filePath} — {e.Message}");
			return false;
		}

		return true;
	}

	private static bool ValidateStlFile(in string filePath)
	{
		const int BinaryHeaderSize = 80;
		const int TriangleCountSize = 4;
		const int TriangleRecordSize = 50; // 12 floats (48 bytes) + 2-byte attribute

		var fileInfo = new FileInfo(filePath);
		if (fileInfo.Length < BinaryHeaderSize + TriangleCountSize)
		{
			Debug.LogError($"STL file too small ({fileInfo.Length} bytes): {filePath}");
			return false;
		}

		using var stream = File.OpenRead(filePath);

		// Check for ASCII STL (starts with "solid")
		var header = new byte[BinaryHeaderSize];
		stream.Read(header, 0, header.Length);
		var headerStr = System.Text.Encoding.ASCII.GetString(header, 0, 5);
		if (headerStr == "solid")
		{
			// Likely ASCII STL — let Assimp handle parsing
			return true;
		}

		// Binary STL: validate triangle count vs file size
		var countBytes = new byte[TriangleCountSize];
		stream.Read(countBytes, 0, countBytes.Length);
		var triangleCount = BitConverter.ToUInt32(countBytes, 0);

		var expectedSize = (long)BinaryHeaderSize + TriangleCountSize + (long)triangleCount * TriangleRecordSize;
		if (fileInfo.Length < expectedSize)
		{
			Debug.LogError($"STL file corrupted: expected {expectedSize} bytes for {triangleCount} triangles, got {fileInfo.Length} bytes: {filePath}");
			return false;
		}

		return true;
	}

	private static SN.Quaternion GetRotationByFileExtension(in string fileExtension, in string meshPath)
	{
		if (fileExtension == ".obj" || fileExtension == ".stl")
			return Quaternion.Euler(90, -90, 0).ToNumerics();
		else if (fileExtension == ".dae")
			return Quaternion.Euler(0, -90, 0).ToNumerics();
		else // ".fbx" or etc
			return Quaternion.identity.ToNumerics();
	}

	private static SN.Quaternion ToNumerics(this Quaternion q)
	{
		return new SN.Quaternion(q.x, q.y, q.z, q.w);
	}

	private static SN.Matrix4x4 Transpose(this SN.Matrix4x4 m)
	{
		return SN.Matrix4x4.Transpose(m);
	}

	private static Color ToUnity(this SN.Vector4 color)
		=> (color == null) ? Color.clear : new Color(color.X, color.Y, color.Z, color.W);

	private static Matrix4x4 ToUnity(this SN.Matrix4x4 m)
		=> new Matrix4x4(
			new Vector4(m.M11, m.M21, m.M31, m.M41),
			new Vector4(m.M12, m.M22, m.M32, m.M42),
			new Vector4(m.M13, m.M23, m.M33, m.M43),
			new Vector4(m.M14, m.M24, m.M34, m.M44)
		);

	/// <summary>
	/// Decompose a 4x4 transform matrix into position, rotation, and scale,
	/// correctly handling negative scales (reflections) that can occur in
	/// FBX files exported from tools like Blender.
	/// Unity's Matrix4x4.lossyScale and .rotation do not preserve negative
	/// scale signs, causing mirrored objects to appear flipped.
	/// </summary>
	private static void DecomposeTransformMatrix(
		this Matrix4x4 matrix,
		out Vector3 position,
		out Quaternion rotation,
		out Vector3 scale)
	{
		position = matrix.GetPosition();

		// Extract column vectors of the 3x3 rotation-scale sub-matrix
		var col0 = new Vector3(matrix.m00, matrix.m10, matrix.m20);
		var col1 = new Vector3(matrix.m01, matrix.m11, matrix.m21);
		var col2 = new Vector3(matrix.m02, matrix.m12, matrix.m22);

		// Compute scale magnitudes
		var sx = col0.magnitude;
		var sy = col1.magnitude;
		var sz = col2.magnitude;

		// Detect reflection via determinant of the 3x3 sub-matrix.
		// A negative determinant means an odd number of axes are mirrored.
		var det = Vector3.Dot(col0, Vector3.Cross(col1, col2));
		if (det < 0f)
		{
			sx = -sx;
		}

		scale = new Vector3(sx, sy, sz);

		// Normalize columns to extract pure rotation
		if (Mathf.Abs(sx) > Mathf.Epsilon) col0 /= sx;
		if (Mathf.Abs(sy) > Mathf.Epsilon) col1 /= sy;
		if (Mathf.Abs(sz) > Mathf.Epsilon) col2 /= sz;

		// Build pure rotation matrix
		var rotMatrix = Matrix4x4.identity;
		rotMatrix.m00 = col0.x; rotMatrix.m10 = col0.y; rotMatrix.m20 = col0.z;
		rotMatrix.m01 = col1.x; rotMatrix.m11 = col1.y; rotMatrix.m21 = col1.z;
		rotMatrix.m02 = col2.x; rotMatrix.m12 = col2.y; rotMatrix.m22 = col2.z;

		rotation = rotMatrix.rotation;
	}

	private static Assimp.Scene GetScene(in string targetPath, in string subMesh = null)
	{
		if (!File.Exists(targetPath))
		{
			Debug.LogWarning("File doesn't exist: " + targetPath);
			return null;
		}

		// logstream.Attach();

		var fileExtension = Path.GetExtension(targetPath).ToLower();

		if (!CheckFileSupport(fileExtension))
		{
			Debug.LogWarning("Unsupported file extension: " + fileExtension + " -> " + targetPath);
			return null;
		}

		if (!ValidateMeshFile(targetPath))
		{
			return null;
		}

		if (fileExtension == ".stl" && !ValidateStlFile(targetPath))
		{
			return null;
		}

#if UNITY_EDITOR
		LoadLog.Add("Importing mesh", targetPath);
#endif

		try {
			using var importer = new Assimp.AssimpContext();
			var postProcessFlags = fileExtension == ".stl"
				? (PostProcessFlags & ~Assimp.PostProcessSteps.GenerateNormals) |
				  Assimp.PostProcessSteps.GenerateSmoothNormals
				: PostProcessFlags;
			var scene = importer.ImportFile(targetPath, postProcessFlags);

			// Remove cameras
			scene.Cameras.Clear();

			var rootNode = scene.RootNode;
			if (!string.IsNullOrEmpty(subMesh))
			{
				// Debug.Log(subMesh);
				var foundSubMesh = rootNode.FindNode(subMesh);
				if (foundSubMesh != null && foundSubMesh != rootNode)
				{
					// Re-parenting directly under the root drops the transforms of the
					// intermediate ancestors; fold them into the submesh node first.
					var subMeshTransform = foundSubMesh.Transform;
					for (var ancestor = foundSubMesh.Parent; ancestor != null && ancestor != rootNode; ancestor = ancestor.Parent)
					{
						subMeshTransform = ancestor.Transform * subMeshTransform;
					}
					foundSubMesh.Transform = subMeshTransform;

					rootNode.Children.Clear();
					// Debug.Log($"submesh({subMesh}) exist");
					rootNode.Children.Add(foundSubMesh);
				}
				else if (foundSubMesh == null)
				{
					rootNode.Children.Clear();
				}
			}

			// var metaData = scene.Metadata;
			// foreach (var metaDataSet in metaData)
			// {
			// 	var metaDataKey = metaDataSet.Key;
			// 	var metaDataValue = metaDataSet.Value;
			// 	Debug.Log($"{metaDataKey} : {metaDataValue}");
			// }

			// Rotate meshes for Unity world since all 3D object meshes are oriented to right handed coordinates
			var meshRotation = GetRotationByFileExtension(fileExtension, targetPath);
			rootNode.Transform = SN.Matrix4x4.CreateFromQuaternion(meshRotation).Transpose() * rootNode.Transform;

			return scene;
		}
		catch (Assimp.AssimpException e)
		{
			Debug.LogError(e.Message);
		}

		return null;
	}
}