/*
 * Copyright (c) 2024 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using UnityEngine;
using System.Collections.Generic;
using System.IO;
using System;

public static class ProceduralHeightmap
{
	private static readonly string terrainShaderName = "Universal Render Pipeline/Terrain/Lit";
	private static readonly Shader TerrainShader = Shader.Find(terrainShaderName);

	private static readonly int DetailResolutionRate = 2;
	private static readonly int MinDetailResolution = 8;
	private static readonly float DefaultSmootheness = 0.3f;
	private static readonly float BaseMapDistance = 100f;
	private static readonly int MinAlphamapResolution = 16;
	private static readonly int MaxAlphamapResolution = 1024;

	/// <summary>
	/// Resamples the whole image over the terrain grid using the Gazebo convention:
	/// image columns run along SDF +x, the image top row is SDF +y.
	/// Unity terrain heights are indexed [z, x] = [SDF x, SDF -y].
	/// </summary>
	private static void UpdateHeightMap(this TerrainData terrainData, in Texture2D heightmapTexture)
	{
		var resolution = terrainData.heightmapResolution;
		var heightValues = new float[resolution, resolution];

		var pixels = heightmapTexture.GetPixels();
		var textureWidth = heightmapTexture.width;
		var textureHeight = heightmapTexture.height;
		var step = 1f / (resolution - 1);

		for (var zIndex = 0; zIndex < resolution; zIndex++)
		{
			// Unity z (SDF +x): image columns, left to right
			var u = zIndex * step * (textureWidth - 1);

			for (var xIndex = 0; xIndex < resolution; xIndex++)
			{
				// Unity x (SDF -y): image rows from the top down; GetPixels() rows are bottom-up
				var v = (1f - xIndex * step) * (textureHeight - 1);
				heightValues[zIndex, xIndex] = SampleGray(pixels, textureWidth, textureHeight, u, v);
			}
		}

		terrainData.SetHeights(0, 0, heightValues);
		terrainData.SyncHeightmap();
	}

	private static float SampleGray(in Color[] pixels, in int width, in int height, in float u, in float v)
	{
		var x0 = Mathf.Clamp((int)u, 0, width - 1);
		var y0 = Mathf.Clamp((int)v, 0, height - 1);
		var x1 = Mathf.Min(x0 + 1, width - 1);
		var y1 = Mathf.Min(y0 + 1, height - 1);
		var tx = u - x0;
		var ty = v - y0;

		var bottom = Mathf.Lerp(Gray(pixels[y0 * width + x0]), Gray(pixels[y0 * width + x1]), tx);
		var top = Mathf.Lerp(Gray(pixels[y1 * width + x0]), Gray(pixels[y1 * width + x1]), tx);
		return Mathf.Lerp(bottom, top, ty);
	}

	private static float Gray(in Color pixel)
	{
		return 0.299f * pixel.r + 0.587f * pixel.g + 0.114f * pixel.b;
	}

	/// <summary>
	/// Gazebo heightmap blending: blend[i] fades layer i + 1 in over the layers below it,
	/// starting at min_height (terrain-local height) over fade_dist; each layer is painted
	/// on top of the result of the layers below it.
	/// </summary>
	private static void UpdateAlphamaps(this TerrainData terrainData, in List<SDFormat.Heightmap.Blend> blends)
	{
		var layerCount = terrainData.alphamapLayers;
		if (layerCount < 2)
		{
			return;
		}

		var resolution = Mathf.Clamp(Mathf.NextPowerOfTwo(terrainData.heightmapResolution - 1), MinAlphamapResolution, MaxAlphamapResolution);
		terrainData.alphamapResolution = resolution;

		var blendCount = Mathf.Min(blends.Count, layerCount - 1);
		var alphamaps = new float[resolution, resolution, layerCount];
		var step = 1f / (resolution - 1);

		for (var zIndex = 0; zIndex < resolution; zIndex++)
		{
			for (var xIndex = 0; xIndex < resolution; xIndex++)
			{
				var height = terrainData.GetInterpolatedHeight(xIndex * step, zIndex * step);

				var remaining = 1f;
				for (var layer = layerCount - 1; layer > 0; layer--)
				{
					var weight = (layer - 1 < blendCount) ? BlendWeight(height, blends[layer - 1]) : 0f;
					alphamaps[zIndex, xIndex, layer] = remaining * weight;
					remaining *= 1f - weight;
				}
				alphamaps[zIndex, xIndex, 0] = remaining;
			}
		}

		terrainData.SetAlphamaps(0, 0, alphamaps);
	}

	private static float BlendWeight(in float height, in SDFormat.Heightmap.Blend blend)
	{
		var minHeight = (float)blend.MinHeight;
		var fadeDistance = (float)blend.FadeDistance;

		if (fadeDistance <= 0f)
		{
			return (height > minHeight) ? 1f : 0f;
		}

		return Mathf.Clamp01((height - minHeight) / fadeDistance);
	}

	private static byte[] GetBytesFromImage(in string imagePath)
	{
		try
		{
			return File.ReadAllBytes(imagePath);
		}
		catch (Exception e)
		{
			Debug.LogError("Failed to load image: " + e.Message);
		}

		return null;
	}

	/// <returns>Terrain size in Unity axes, or zero when the image could not be loaded.</returns>
	public static Vector3 GenerateHeightMap(this GameObject heightmapObject, in SDFormat.Heightmap property, in bool isVisualMesh)
	{
		var byteArray = GetBytesFromImage(property.Uri);
		if (byteArray == null)
		{
			return Vector3.zero;
		}

		var parentObject = heightmapObject.transform.parent;

		TerrainData terrainData = null;

		if (isVisualMesh)
		{
			var terrainCollider = parentObject.parent.GetComponentInChildren<TerrainCollider>();
			if (terrainCollider != null)
			{
				terrainData = terrainCollider.terrainData;
			}
		}
		else
		{
			var terrain = parentObject.parent.GetComponentInChildren<Terrain>();
			if (terrain != null)
			{
				terrainData = terrain.terrainData;
			}
		}

		if (terrainData == null)
		{
			terrainData = new TerrainData
			{
				name = Path.GetFileNameWithoutExtension(property.Uri)
			};

			var texture = new Texture2D(0, 0);

			texture.LoadImage(byteArray, false);

			if (texture.width != texture.height)
			{
				Debug.LogWarningFormat(
					"Width={0}, Height={1}, Texture({2}) is not same!! Not proper for heightmap",
					texture.width, texture.height, property.Uri);
			}

			// Unity needs 2^n + 1; Gazebo heightmaps already are (e.g. 129 stays 129, not 257).
			terrainData.heightmapResolution = Mathf.NextPowerOfTwo(Mathf.Max(texture.width, texture.height) - 1) + 1;

			var sampling = (int)(property.Sampling * MinDetailResolution);
			terrainData.SetDetailResolution(sampling * DetailResolutionRate, sampling);

			terrainData.UpdateHeightMap(texture);

			var terrainSize = SDF2Unity.Scale(property.Size);
			var DefaultTerrainSize = new Vector3(texture.width, 1f, texture.height);
			terrainData.size = (terrainSize == Vector3.one) ? DefaultTerrainSize : terrainSize;

			if (Application.isPlaying)
			{
				UnityEngine.Object.Destroy(texture);
			}
			else
			{
				UnityEngine.Object.DestroyImmediate(texture);
			}
		}

		if (isVisualMesh)
		{
			var terrainLayers = new TerrainLayer[property.Textures.Count];
			for (var i = 0; i < property.Textures.Count; i++)
			{
				var elem = property.Textures[i];
				var terrainLayer = new TerrainLayer
				{
					name = Path.GetFileNameWithoutExtension(elem.Diffuse),
					diffuseTexture = MeshLoader.GetTexture(elem.Diffuse),
					normalMapTexture = MeshLoader.GetTexture(elem.Normal),
					tileSize = Vector2.one * (int)elem.Size,
					smoothness = DefaultSmootheness
				};

				terrainLayers[i] = terrainLayer;
			}

			terrainData.terrainLayers = terrainLayers;
			terrainData.UpdateAlphamaps(property.Blends);

			var terrain = heightmapObject.AddComponent<Terrain>();
			terrain.materialTemplate = new Material(TerrainShader)
			{
				hideFlags = HideFlags.DontUnloadUnusedAsset
			};
			terrain.terrainData = terrainData;
			terrain.drawInstanced = true;
			terrain.basemapDistance = BaseMapDistance;
			terrain.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
		}
		else
		{
			var terrainCollider = heightmapObject.AddComponent<TerrainCollider>();
			terrainCollider.terrainData = terrainData;
		}

		heightmapObject.tag = TagNames.Geometry;

		return terrainData.size;
	}
}