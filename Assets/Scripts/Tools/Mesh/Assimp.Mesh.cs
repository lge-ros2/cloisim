/*
 * Copyright (c) 2020 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */
#define ENABLE_MESH_CACHE

using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

public static partial class MeshLoader
{
	private const string MeshCacheVersion = "lit-material-contract-v1";

#if ENABLE_MESH_CACHE
	private static Dictionary<string, GameObject> MeshCache = new Dictionary<string, GameObject>();
	private const bool MeshCacheEnabled = true;

	// Cached GameObjects can be destroyed behind the cache (e.g. in EditMode); evict dead entries.
	private static bool TryGetCachedMesh(string key, out GameObject cached)
	{
		if (MeshCache.TryGetValue(key, out cached) && cached != null)
		{
			return true;
		}

		MeshCache.Remove(key);
		cached = null;
		return false;
	}

	private static bool IsMeshCached(string key) => TryGetCachedMesh(key, out _);
#else
	private const bool MeshCacheEnabled = false;

	private static bool IsMeshCached(string key) => false;
#endif

	public static Texture2D GetTexture(in string textureFullPath)
	{
		if (!string.IsNullOrEmpty(textureFullPath) && File.Exists(textureFullPath))
		{
			if (textureFullPath.EndsWith(".tga"))
			{
				var texture = TextureUtil.LoadTGA(textureFullPath);
				if (texture != null)
				{
					texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
					return texture;
				}
				else
				{
					Debug.LogWarning($"Cannot Load TGA file: {textureFullPath}");
				}
			}
			else
			{
				var byteArray = File.ReadAllBytes(textureFullPath);
				if (byteArray != null && byteArray.Length > 0)
				{
					// Enable mipmaps for better distance rendering performance.
					// The mip chain must be rebuilt after runtime LoadImage/compression,
					// otherwise distant shading collapses to flat low-frequency tones.
					var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
					if (texture.LoadImage(byteArray))
					{
						texture.name = Path.GetFileName(textureFullPath);
						texture.filterMode = FilterMode.Trilinear;
						texture.anisoLevel = 4;
						// Compress texture to reduce GPU memory bandwidth (requires dimensions multiple of 4)
						if (texture.width % 4 == 0 && texture.height % 4 == 0)
						{
							texture.Compress(true);
						}
						// Free the CPU-side copy to reduce RAM usage
						texture.Apply(true, true);
						texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
						return texture;
					}
					else
					{
						Debug.LogWarning($"Cannot load texture file: {textureFullPath}");
					}
				}
			}
		}

		return null;
	}

	/// <summary>
	/// Pre-load all embedded textures from an Assimp scene.
	/// FBX files can embed textures directly; Assimp references them with "*N" paths.
	/// </summary>
	private static Dictionary<string, Texture2D> LoadEmbeddedTextures(Assimp.Scene scene)
	{
		var textures = new Dictionary<string, Texture2D>();

		if (scene == null || !scene.HasTextures)
			return textures;

		for (var i = 0; i < scene.TextureCount; i++)
		{
			var embeddedTex = scene.Textures[i];
			if (embeddedTex.IsCompressed)
			{
				var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
				if (texture.LoadImage(embeddedTex.CompressedData))
				{
					texture.name = $"embedded_{i}";
					texture.filterMode = FilterMode.Trilinear;
					if (texture.width % 4 == 0 && texture.height % 4 == 0)
					{
						texture.Compress(true);
					}
					// Free the CPU-side copy to reduce RAM usage
					texture.Apply(true, true);
					texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
					textures[$"*{i}"] = texture;
				}
				else
					Debug.LogWarning($"Failed to load embedded texture at index {i}");
			}
		}

		return textures;
	}

	private static Texture2D TryLoadTexture(
		string filePath,
		IEnumerable<string> textureDirectories,
		Dictionary<string, Texture2D> embeddedTextures = null)
	{
		if (string.IsNullOrEmpty(filePath))
			return null;

		// Check pre-loaded embedded textures first (Assimp "*N" convention)
		if (embeddedTextures != null && embeddedTextures.TryGetValue(filePath, out var embeddedTex))
			return embeddedTex;

		if (filePath.Contains("model://"))
			filePath = filePath.Replace("model://", "");

		// Normalize path separators (Windows backslashes from cross-platform FBX files)
		filePath = filePath.Replace('\\', '/');

		// Strip Blender's "//" relative path prefix
		if (filePath.StartsWith("//"))
			filePath = filePath.Substring(2);

		// Strip leading slash from absolute paths so Path.Combine works with search directories
		if (Path.IsPathRooted(filePath))
			filePath = Path.GetFileName(filePath);

		// Try the (cleaned) path against all search directories
		foreach (var dir in textureDirectories)
		{
			var fullPath = Path.Combine(dir, filePath);
			if (File.Exists(fullPath))
				return GetTexture(fullPath);
		}

		// If the path contained subdirectories and didn't match, try just the filename
		var fileName = Path.GetFileName(filePath);
		if (fileName != filePath)
		{
			foreach (var dir in textureDirectories)
			{
				var fullPath = Path.Combine(dir, fileName);
				if (File.Exists(fullPath))
					return GetTexture(fullPath);
			}
		}

		Debug.LogWarning($"Texture not found: {filePath}");
		return null;
	}

	private static List<Material> ToUnity(this List<Assimp.Material> sceneMaterials, in string meshPath, Assimp.Scene scene = null)
	{
		var parentPath = Directory.GetParent(meshPath).FullName;
		var textureDirectories = GetRootTexturePaths(parentPath);
		var embeddedTextures = LoadEmbeddedTextures(scene);
		var materials = new List<Material>();
		var logs = new StringBuilder();

		foreach (var sceneMat in sceneMaterials)
		{
			var mat = SDF2Unity.CreateMaterial(sceneMat.Name);

			if (sceneMat.HasColorDiffuse)
			{
				// Force alpha to 1.0 when setting diffuse color.
				// Blender FBX exports may store Principled BSDF Alpha in ColorDiffuse.W,
				// which incorrectly triggers transparent mode for opaque materials.
				// Actual transparency is handled by the HasOpacity check below.
				var diffuseColor = sceneMat.ColorDiffuse.ToUnity();
				diffuseColor.a = 1.0f;
				mat.SetBaseColor(diffuseColor);
				// logs.AppendLine($"HasColorDiffuse({sceneMat.ColorDiffuse.ToUnity()}) for {sceneMat.Name}");
			}

			// Blender FBX exporter stores Principled BSDF Alpha as Opacity (separate float).
			// Only apply transparency when the explicit Opacity property indicates it.
			// COLLADA quirk: <transparency>0</transparency> means fully opaque per spec, but Assimp
			// computes opacity = transparent_alpha * transparency = 0, yielding Opacity=0.
			// Guard against this only for .dae; other formats (FBX, OBJ) use Opacity=0 legitimately.
			var isCollada = Path.GetExtension(meshPath).ToLowerInvariant() == ".dae";
			if (sceneMat.HasOpacity && sceneMat.Opacity < 1.0f && !(isCollada && sceneMat.Opacity == 0.0f))
			{
				var baseColor = mat.GetColor(ShaderProps.BaseColor);
				baseColor.a = sceneMat.Opacity;
				mat.SetBaseColor(baseColor);
				logs.AppendLine($"HasOpacity({sceneMat.Opacity}) applied transparency for {sceneMat.Name}");
			}

			if (sceneMat.HasColorEmissive)
			{
				mat.SetEmission(sceneMat.ColorEmissive.ToUnity());
				// logs.AppendLine($"HasColorEmissive({sceneMat.ColorEmissive.ToUnity()}) for {sceneMat.Name}");
			}

			if (sceneMat.HasColorSpecular)
			{
				// Assimp's constant specular color is typically a legacy Phong/gloss term,
				// not a reliable URP Lit F0 input. Enabling Lit's specular workflow from a
				// flat color here tends to suppress diffuse albedo too aggressively and
				// makes imported textured materials look flat. Keep metallic workflow unless
				// there is an actual specular map to justify specular setup.
				var specColor = sceneMat.ColorSpecular.ToUnity();
				logs.AppendLine($"HasColorSpecular({specColor}) ignored as constant specular color import on {sceneMat.Name}");
			}

			if (sceneMat.HasColorTransparent)
			{
#if false
				var baseColor = mat.GetColor(ShaderProps.BaseColor);
				baseColor.a = 1f - sceneMat.ColorTransparent.W;
				mat.SetColor(ShaderProps.BaseColor, baseColor);
				mat.SetFloat("_Surface", 1f);
				mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
				mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");

				logs.AppendLine($"HasColorTransparent({sceneMat.ColorTransparent.ToUnity()}) experimentally support for {sceneMat.Name}");
#else
				logs.AppendLine($"HasColorTransparent({sceneMat.ColorSpecular.ToUnity()}) not support for {sceneMat.Name}");
#endif
			}

			if (sceneMat.HasShininess)
			{
				// Blender FBX exports Principled BSDF Roughness as Shininess.
				// Unity uses Smoothness (inverse of Roughness): Smoothness = 1 - Roughness
				var smoothness = Mathf.Clamp01(1.0f - sceneMat.Shininess);
				mat.SetFloat(ShaderProps.Smoothness, smoothness);
				logs.AppendLine($"HasShininess({sceneMat.Shininess}) -> Smoothness({smoothness}) for {sceneMat.Name}");
			}

			if (sceneMat.HasReflectivity)
			{
				var smoothness = Mathf.Clamp01(1.0f - (float)sceneMat.Reflectivity);
				mat.SetFloat(ShaderProps.Smoothness, smoothness);
				logs.AppendLine($"HasReflectivity({sceneMat.Reflectivity}) -> Smoothness({smoothness}) for {sceneMat.Name}");
			}

			var hasBaseColorTexture = false;
			if (sceneMat.HasTextureDiffuse)
			{
				var tex = TryLoadTexture(sceneMat.TextureDiffuse.FilePath, textureDirectories, embeddedTextures);
				if (tex != null)
				{
					mat.SetTexture(ShaderProps.BaseMap, tex);
					hasBaseColorTexture = true;
				}
			}

			if (!hasBaseColorTexture && sceneMat.IsPBRMaterial && sceneMat.PBR.HasTextureBaseColor)
			{
				var tex = TryLoadTexture(sceneMat.PBR.TextureBaseColor.FilePath, textureDirectories, embeddedTextures);
				if (tex != null)
				{
					mat.SetTexture(ShaderProps.BaseMap, tex);
					logs.AppendLine($"HasTextureBaseColor({sceneMat.PBR.TextureBaseColor.FilePath}) for {sceneMat.Name}");
				}
			}

			if (sceneMat.HasTextureNormal)
			{
				var tex = TryLoadTexture(sceneMat.TextureNormal.FilePath, textureDirectories, embeddedTextures);
				if (tex != null)
				{
					mat.SetTexture(ShaderProps.BumpMap, tex);
				}
				logs.AppendLine($"HasTextureNormal({sceneMat.TextureNormal.FilePath}) for {sceneMat.Name}");
			}

			if (sceneMat.HasBumpScaling)
			{
				mat.SetFloat("_BumpScale", sceneMat.BumpScaling);
				logs.AppendLine($"HasBumpScaling({sceneMat.BumpScaling}) for {sceneMat.Name}");
			}

			if (sceneMat.HasTextureSpecular)
			{
				var tex = TryLoadTexture(sceneMat.TextureSpecular.FilePath, textureDirectories, embeddedTextures);
				if (tex != null)
				{
					mat.UseSpecularWorkflow();
					mat.SetFloat(ShaderProps.SmoothnessTextureChannel, 0f);
					mat.SetTexture(ShaderProps.SpecGlossMap, tex);
				}
			}

			if (sceneMat.HasTextureEmissive)
			{
				var tex = TryLoadTexture(sceneMat.TextureEmissive.FilePath, textureDirectories, embeddedTextures);
				if (tex != null)
				{
					mat.SetTexture(ShaderProps.EmissionMap, tex);
					if (mat.GetColor(ShaderProps.EmissionColor).maxColorComponent <= 0f)
					{
						mat.SetColor(ShaderProps.EmissionColor, Color.white);
					}
				}
			}

			if (sceneMat.HasTextureOpacity)
			{
				// Blender FBX often exports TextureOpacity even for fully opaque materials.
				// Transparency is already handled via the HasOpacity scalar check above,
				// so we only log this for diagnostics and do NOT enable transparent mode here.
				logs.AppendLine($"HasTextureOpacity({sceneMat.TextureOpacity.FilePath}) ignored for {sceneMat.Name} (transparency handled via HasOpacity)");
			}

#if UNITY_EDITOR
			if (sceneMat.HasColorAmbient)
			{
				logs.AppendLine($"HasColorAmbient({sceneMat.ColorAmbient.ToUnity()}) but not support for {sceneMat.Name}");
			}

			if (sceneMat.HasColorReflective)
			{
				logs.AppendLine($"HasColorReflective({sceneMat.ColorReflective.ToUnity()}) but not support for {sceneMat.Name}");
			}

			if (sceneMat.HasTextureAmbient)
			{
				logs.AppendLine($"HasTextureAmbient({sceneMat.TextureAmbient.FilePath}) but not support for {sceneMat.Name}");
			}

			if (sceneMat.HasTextureDisplacement)
			{
				logs.AppendLine($"HasTextureDisplacement({sceneMat.TextureDisplacement.FilePath}) but not support for {sceneMat.Name}");
			}

			if (sceneMat.HasTextureHeight)
			{
				logs.AppendLine($"HasTextureHeight({sceneMat.TextureHeight.FilePath}) but not support for {sceneMat.Name}");
			}

			if (sceneMat.HasTextureReflection)
			{
				logs.AppendLine($"HasTextureReflection({sceneMat.TextureReflection.FilePath}) but not support for {sceneMat.Name}");
			}

			if (sceneMat.HasTextureLightMap)
			{
				logs.AppendLine($"HasTextureLightMap({sceneMat.TextureLightMap.FilePath}) but not support for {sceneMat.Name}");
			}
#endif
			mat.RefreshLitKeywords();
			materials.Add(mat);
		}

		if (logs.Length > 0)
		{
			var meshFileName = Path.GetFileName(meshPath);
			foreach (var line in logs.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
			{
				LoadLog.Add("MeshLoader.LoadMaterials", $"{meshFileName}: {line.TrimEnd('\r')}", LogType.Warning);
			}
		}

		return materials;
	}

	private static MeshMaterialList ToUnity(this IReadOnlyList<Assimp.Mesh> sceneMeshes)
	{
		var meshMatList = new MeshMaterialList();

		foreach (var sceneMesh in sceneMeshes)
		{
			var newMesh = new Mesh
			{
				name = sceneMesh.Name
			};
			// Debug.Log(newMesh.name + ": " + sceneMesh.VertexCount + " vertices, " + sceneMesh.FaceCount + " faces, " + sceneMesh.MaterialIndex + " material index");

			if (sceneMesh.VertexCount < 3)
			{
				Debug.LogWarning($"{sceneMesh.Name}: Vertex count is less thean 3");
				meshMatList.Add(new MeshMaterial(newMesh, sceneMesh.MaterialIndex));
				continue;
			}

			// Vertices
			if (sceneMesh.HasVertices)
			{
				newMesh.indexFormat = (sceneMesh.VertexCount >= ushort.MaxValue) ? IndexFormat.UInt32 : IndexFormat.UInt16;

				var vertices = new Queue<Vector3>();
				foreach (var v in sceneMesh.Vertices)
					vertices.Enqueue(new Vector3(v.X, v.Y, v.Z));

				newMesh.vertices = vertices.ToArray();
			}

			// UV (texture coordinate)
			for (var channelIndex = 0; channelIndex < sceneMesh.TextureCoordinateChannelCount; channelIndex++)
			{
				if (sceneMesh.HasTextureCoords(channelIndex))
				{
					var uvs = new Queue<Vector2>();
					foreach (var uv in sceneMesh.TextureCoordinateChannels[channelIndex])
						uvs.Enqueue(new Vector2(uv.X, uv.Y));

					switch (channelIndex)
					{
						case 0:
							newMesh.uv = uvs.ToArray();
							break;
						case 1:
							newMesh.uv2 = uvs.ToArray();
							break;
						case 2:
							newMesh.uv3 = uvs.ToArray();
							break;
						case 3:
							newMesh.uv4 = uvs.ToArray();
							break;
						case 4:
							newMesh.uv5 = uvs.ToArray();
							break;
						case 5:
							newMesh.uv6 = uvs.ToArray();
							break;
						case 6:
							newMesh.uv7 = uvs.ToArray();
							break;
						case 7:
							newMesh.uv8 = uvs.ToArray();
							break;
						default:
							Debug.LogWarning("Invalid channelIndex: " + channelIndex);
							break;
					}
				}
			}

			// Vertex Color (Unity only supports a single color channel)
			if (sceneMesh.VertexColorChannelCount > 0 && sceneMesh.HasVertexColors(0))
			{
				var colors = new Queue<Color>();
				foreach (var c in sceneMesh.VertexColorChannels[0])
					colors.Enqueue(new Color(c.X, c.Y, c.Z, c.W));

				newMesh.colors = colors.ToArray();
			}

			// Triangles
			if (sceneMesh.HasFaces)
			{
				var indices = new Queue<int>();
				foreach (var face in sceneMesh.Faces)
				{
					if (face.IndexCount == 3)
					{
						indices.Enqueue(face.Indices[2]);
						indices.Enqueue(face.Indices[1]);
						indices.Enqueue(face.Indices[0]);
					}
					else if (face.IndexCount == 2)
					{
						indices.Enqueue(face.Indices[0]);
						indices.Enqueue(face.Indices[1]);
						indices.Enqueue(face.Indices[0]);
					}
					else
					{
						Debug.LogWarning("invalid face index count=" + face.IndexCount);
					}
				}

				newMesh.triangles = indices.ToArray();
			}

			// Normals
			if (sceneMesh.HasNormals)
			{
				var normals = new Queue<Vector3>();
				foreach (var n in sceneMesh.Normals)
					normals.Enqueue(new Vector3(n.X, n.Y, n.Z));

				newMesh.normals = normals.ToArray();
			}

			// Tangent
			if (sceneMesh.HasTangentBasis)
			{
				var tangents = new Queue<Vector4>();
				foreach (var t in sceneMesh.Tangents)
				{
					// Debug.Log(t);
					tangents.Enqueue(new Vector4(t.X, t.Y, t.Z, 1));
				}

				// foreach (var t in sceneMesh.BiTangents)
				// {
				// 	// Debug.Log(t);
				// 	tangents.Enqueue(new Vector4(t.X, t.Y, t.Z, 1));
				// }

				newMesh.tangents = tangents.ToArray();
			}

			// Debug.Log("Done - " + sceneMesh.Name + ", " + newMesh.vertexCount + " : " + sceneMesh.MaterialIndex + ", " + newMesh.bindposes.LongLength);
			meshMatList.Add(new MeshMaterial(newMesh, sceneMesh.MaterialIndex));
		}

		return meshMatList;
	}

	private static GameObject ToUnityMeshObject(
		this Assimp.Node node,
		in MeshMaterialList meshMatList,
		in Dictionary<string, Assimp.Light> lightMap = null)
	{
		var nodeObject = new GameObject(node.Name);
		// Debug.Log($"ToUnityMeshObject : {node.Name} {node.Transform}");

		// Set Mesh
		if (node.HasMeshes)
		{
			foreach (var index in node.MeshIndices)
			{
				var meshMat = meshMatList[index];

				var subObject = new GameObject(meshMat.mesh.name);

				var meshFilter = subObject.AddComponent<MeshFilter>();
				meshFilter.sharedMesh = meshMat.mesh;

				var meshRenderer = subObject.AddComponent<MeshRenderer>();
				meshRenderer.sharedMaterial = meshMat.material;
				meshRenderer.allowOcclusionWhenDynamic = true;
				meshRenderer.receiveShadows = true;

				subObject.AddComponent<URTSceneChangeNotifier>();

				subObject.transform.SetParent(nodeObject.transform, true);
				// Debug.Log($"[MeshAssign] Node='{node.Name}' MeshIndex={index} Mesh='{meshMat.mesh.name}' MatIdx={meshMat.materialIndex} Mat='{meshMat.material?.name}'");
			}
		}

		// Set Light
		if (lightMap != null && lightMap.ContainsKey(node.Name))
		{
			lightMap[node.Name].ApplyLightToNode(nodeObject);
		}

		// Convert Assimp transform into Unity transform
		// Use proper decomposition that preserves negative scale (reflection)
		var nodeTransformMatrix = node.Transform.ToUnity();
		nodeTransformMatrix.DecomposeTransformMatrix(out var localPos, out var localRot, out var localScale);
		nodeObject.transform.localPosition = localPos;
		nodeObject.transform.localRotation = localRot;
		nodeObject.transform.localScale = localScale;

		if (node.HasChildren)
		{
			foreach (var child in node.Children)
			{
				var hasLight = lightMap != null && lightMap.ContainsKey(child.Name);
				if (!hasLight && child.ChildrenCount() == 0)
				{
					continue;
				}

				// Debug.Log(" => Child Object: " + child.Name + " " + child.Transform);
				var childObject = child.ToUnityMeshObject(meshMatList, lightMap);
				childObject.transform.SetParent(nodeObject.transform, false);
			}
		}

		return nodeObject;
	}

	private static int ChildrenCount(this Assimp.Node node)
	{
		var childrenCount = 0;
		foreach (var child in node.Children)
		{
		 	childrenCount += child.ChildrenCount();
		}
		return node.ChildCount + node.MeshCount + childrenCount;
	}

	// Runs the (thread-safe, Unity-API-free) Assimp parse on a worker thread so the
	// main thread keeps rendering frames instead of freezing for the whole file load.
	public static IEnumerator CreateMeshObject(string meshPath, Action<GameObject> onCreated, string subMesh = null)
	{
		var cacheKey = MakeMeshKey(meshPath, subMesh);

#if !ENABLE_MESH_CACHE
		GameObject sceneMeshObject;
#else
		GameObject cachedMeshObject;
		if (TryGetCachedMesh(cacheKey, out cachedMeshObject))
		{
			// Served from the cache: the prefetched parse (if any) is not needed.
			ReleasePrefetchedScene(cacheKey);
#if UNITY_EDITOR
			LoadLog.Add("MeshLoader.Cached", $"{cacheKey} for {meshPath}");
#endif
		}
		else
#endif
		{
			// Use the parse started ahead of time by the prefetcher, otherwise parse now.
			var sceneTask = TakePrefetchedScene(cacheKey) ?? Task.Run(() => GetScene(meshPath, subMesh));
			while (!LoadFrameBudget.TryWait(sceneTask, "meshParse"))
			{
				yield return null;
			}

			// The prefetch session ended (cancelled) before this parse ran: parse it directly.
			if (sceneTask.IsCanceled)
			{
				sceneTask = Task.Run(() => GetScene(meshPath, subMesh));
				while (!LoadFrameBudget.TryWait(sceneTask, "meshParse"))
				{
					yield return null;
				}
			}

			Assimp.Scene scene = null;
			if (sceneTask.IsFaulted)
			{
				Debug.LogError($"Failed to parse mesh({meshPath}): {sceneTask.Exception?.GetBaseException().Message}");
			}
			else
			{
				scene = sceneTask.Result;
			}

			if (scene == null)
			{
				onCreated?.Invoke(null);
				yield break;
			}

			var convertStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();

			// Meshes
			MeshMaterialList meshMatList = null;
			if (scene.HasMeshes)
			{
				// Materials
				List<Material> materials = null;
				if (scene.HasMaterials)
				{
					materials = scene.Materials.ToUnity(meshPath, scene);
				}

				meshMatList = scene.Meshes.ToUnity();
				meshMatList.SetMaterials(materials);
			}

			// Build light map from scene
			var lightMap = scene.HasLights ? scene.BuildLightMap() : null;

			// Create GameObjects from nodes (including lights)
			var createdMeshObject = scene.RootNode.ToUnityMeshObject(meshMatList, lightMap);
			// Debug.Log(createdMeshObject.name + ": " + createdMeshObject.transform.localRotation.eulerAngles);

			createdMeshObject.SetActive(false);
			LoadFrameBudget.AddDiag("meshConvertMs", (System.Diagnostics.Stopwatch.GetTimestamp() - convertStartTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
#if ENABLE_MESH_CACHE
			if (Application.isPlaying)
			{
				UnityEngine.Object.DontDestroyOnLoad(createdMeshObject);
			}
			MeshCache[cacheKey] = createdMeshObject;
			cachedMeshObject = createdMeshObject;
#else
 			sceneMeshObject = createdMeshObject;
#endif
		}

		// Heavy main-thread conversion/instantiation may already have used up this frame's budget.
		if (LoadFrameBudget.ShouldYield)
		{
			yield return null;
		}

#if ENABLE_MESH_CACHE
		if (!TryGetCachedMesh(cacheKey, out cachedMeshObject))
		{
			Debug.LogWarning($"Cached mesh({cacheKey}) was destroyed before instantiation for {meshPath}");
			onCreated?.Invoke(null);
			yield break;
		}
#endif

		var meshObject = new GameObject("Non-Primitive Mesh");
		meshObject.SetActive(true);
		meshObject.tag = TagNames.Geometry;

#if ENABLE_MESH_CACHE
		var sceneMeshObject = UnityEngine.Object.Instantiate(cachedMeshObject);
#endif
		sceneMeshObject.SetActive(true);
		sceneMeshObject.transform.SetParent(meshObject.transform, false);

		onCreated?.Invoke(meshObject);
	}
}