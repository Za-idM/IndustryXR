using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;

namespace TwinSight
{
    public sealed class FactoryEnvironmentRuntime : MonoBehaviour
    {
        Material wall, steel, darkSteel, safetyYellow, pipeBlue, crate;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (SceneManager.GetActiveScene().name != "BulankotronLab") return;
            if (GameObject.Find("Factory Environment Runtime")) return;
            var root = new GameObject("Factory Environment Runtime");
            root.AddComponent<FactoryEnvironmentRuntime>().Build();
        }

        void Build()
        {
            wall = MakeMaterial("Factory Wall", new Color(.27f, .30f, .33f));
            steel = MakeMaterial("Structural Steel", new Color(.19f, .23f, .27f));
            darkSteel = MakeMaterial("Dark Steel", new Color(.075f, .09f, .105f));
            safetyYellow = MakeMaterial("Safety Yellow", new Color(.95f, .58f, .035f));
            pipeBlue = MakeMaterial("Utility Pipe", new Color(.08f, .32f, .48f));
            crate = MakeMaterial("Pallet Wood", new Color(.34f, .20f, .09f));

            Box("Factory Floor", new Vector3(0f, -.14f, .7f), new Vector3(18f, .18f, 16f), darkSteel);
            Box("Rear Wall", new Vector3(0f, 2.55f, 7.65f), new Vector3(18f, 5.4f, .22f), wall);
            Box("Left Wall", new Vector3(-8.9f, 2.55f, .7f), new Vector3(.22f, 5.4f, 14f), wall);
            Box("Right Wall", new Vector3(8.9f, 2.55f, .7f), new Vector3(.22f, 5.4f, 14f), wall);
            Box("Factory Ceiling", new Vector3(0f, 5.2f, .7f), new Vector3(18f, .16f, 14f), steel);

            for (int i = 0; i < 4; i++)
            {
                float z = -4.8f + i * 3.4f;
                Column(-8.25f, z); Column(8.25f, z);
                Box("Roof Beam", new Vector3(0f, 4.88f, z), new Vector3(16.5f, .28f, .24f), steel);
            }

            Cylinder("Blue Air Main", new Vector3(0f, 3.8f, 7.35f), new Vector3(.10f, 8f, .10f), new Vector3(0f, 0f, 90f), pipeBlue);
            Cylinder("Yellow Service Main", new Vector3(0f, 3.35f, 7.32f), new Vector3(.075f, 8f, .075f), new Vector3(0f, 0f, 90f), safetyYellow);
            for (int i = 0; i < 4; i++)
                Cylinder("Pipe Drop", new Vector3(-6f + i * 4f, 2.45f, 7.33f), new Vector3(.075f, .9f, .075f), Vector3.zero, pipeBlue);

            BuildRack(new Vector3(-7.15f, 0f, 2.7f));
            BuildRack(new Vector3(-7.15f, 0f, -1.3f));
            BuildPallet(new Vector3(6.8f, .02f, 3.6f));
            BuildPallet(new Vector3(6.8f, .02f, 1.9f));
            BuildSafetyRails();
            BuildHazardBorder();
            BuildLights();
        }

        void Column(float x, float z)
        {
            Box("Steel Column", new Vector3(x, 2.45f, z), new Vector3(.34f, 5f, .34f), steel);
            Box("Column Guard", new Vector3(x, .34f, z), new Vector3(.58f, .68f, .58f), safetyYellow);
        }

        void BuildRack(Vector3 origin)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                Box("Rack Upright", origin + new Vector3(side * .8f, 1.4f, 0f), new Vector3(.10f, 2.8f, .55f), safetyYellow);
                Box("Rack Upright", origin + new Vector3(side * .8f, 1.4f, 1.15f), new Vector3(.10f, 2.8f, .55f), safetyYellow);
            }
            for (int level = 0; level < 3; level++)
            {
                float y = .32f + level * .95f;
                Box("Rack Shelf", origin + new Vector3(0f, y, .58f), new Vector3(1.75f, .10f, 1.65f), steel);
                Box("Stored Crate", origin + new Vector3(0f, y + .28f, .58f), new Vector3(1.25f, .45f, 1.15f), crate);
            }
        }

        void BuildPallet(Vector3 origin)
        {
            for (int i = -2; i <= 2; i++) Box("Pallet Slat", origin + new Vector3(i * .25f, .08f, 0f), new Vector3(.20f, .12f, 1.25f), crate);
            for (int i = 0; i < 3; i++)
                Cylinder("Storage Drum", origin + new Vector3(-.52f + i * .52f, .7f, 0f), new Vector3(.28f, .65f, .28f), Vector3.zero, i == 1 ? safetyYellow : pipeBlue);
        }

        void BuildSafetyRails()
        {
            for (int i = 0; i < 5; i++)
            {
                float x = -2.6f + i * 1.3f;
                Cylinder("Safety Post", new Vector3(x, .55f, 5.25f), new Vector3(.055f, .55f, .055f), Vector3.zero, safetyYellow);
            }
            Cylinder("Safety Rail", new Vector3(0f, .9f, 5.25f), new Vector3(.055f, 2.65f, .055f), new Vector3(0f, 0f, 90f), safetyYellow);
        }

        void BuildHazardBorder()
        {
            Box("Hazard Front", new Vector3(0f, .012f, -3.25f), new Vector3(7.5f, .025f, .12f), safetyYellow);
            Box("Hazard Rear", new Vector3(0f, .012f, 3.25f), new Vector3(7.5f, .025f, .12f), safetyYellow);
            Box("Hazard Left", new Vector3(-3.75f, .012f, 0f), new Vector3(.12f, .025f, 6.5f), safetyYellow);
            Box("Hazard Right", new Vector3(3.75f, .012f, 0f), new Vector3(.12f, .025f, 6.5f), safetyYellow);
        }

        void BuildLights()
        {
            var diffuser = MakeMaterial("LED Diffuser", new Color(.78f, .86f, .92f));
            diffuser.EnableKeyword("_EMISSION");
            diffuser.SetColor("_EmissionColor", new Color(.72f, .84f, 1f));
            for (int x = -1; x <= 1; x += 2)
                for (int z = -1; z <= 1; z += 2)
                {
                    Vector3 position = new Vector3(x * 4.1f, 4.72f, z * 3f + .7f);
                    Box("LED Fixture", position, new Vector3(2.6f, .08f, .32f), darkSteel);
                    Box("LED Diffuser", position - Vector3.up * .045f, new Vector3(2.5f, .014f, .26f), diffuser);
                    var lightObject = new GameObject("Factory Area Light");
                    lightObject.transform.SetParent(transform, false);
                    lightObject.transform.position = position - Vector3.up * .12f;
                    var factoryLight = lightObject.AddComponent<Light>();
                    factoryLight.type = LightType.Point; factoryLight.range = 9f; factoryLight.intensity = 1.15f;
                    factoryLight.color = new Color(.78f, .87f, 1f); factoryLight.shadows = LightShadows.None;
                }
        }

        GameObject Box(string name, Vector3 position, Vector3 scale, Material material)
        {
            return Primitive(PrimitiveType.Cube, name, position, scale, Vector3.zero, material);
        }

        GameObject Cylinder(string name, Vector3 position, Vector3 scale, Vector3 euler, Material material)
        {
            return Primitive(PrimitiveType.Cylinder, name, position, scale, euler, material);
        }

        GameObject Primitive(PrimitiveType type, string name, Vector3 position, Vector3 scale, Vector3 euler, Material material)
        {
            var go = GameObject.CreatePrimitive(type); go.name = name; go.transform.SetParent(transform, false);
            go.transform.position = position; go.transform.localScale = scale; go.transform.eulerAngles = euler;
            var collider = go.GetComponent<Collider>(); if (collider) Destroy(collider);
            var renderer = go.GetComponent<Renderer>(); renderer.sharedMaterial = material; renderer.shadowCastingMode = ShadowCastingMode.Off;
            return go;
        }

        static Material MakeMaterial(string name, Color color)
        {
            Shader shader = Shader.Find("Standard");
            var material = new Material(shader) { name = name, color = color };
            material.SetFloat("_Glossiness", .28f);
            return material;
        }
    }
}
