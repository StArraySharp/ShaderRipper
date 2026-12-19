using NUnit.Framework;
using ShaderRipper.Data;
using ShaderRipper.Emit;
using ShaderRipper.Game;

namespace ShaderRipper.Tests;

/// <summary>
/// The ShaderLab well-formedness check is what decides whether a translated
/// shader is written at all, so it has to reject the shapes Unity would reject
/// and accept the ones the emitter produces.
/// </summary>
[TestFixture]
public class ShaderLabCheckTests
{
    [Test]
    public void IdenticalVariantBodiesKeepTheirGuardOrderAndFallback()
    {
        const string first = "float4 frag() : SV_Target { return 1.0; }";
        const string second = "float4 frag() : SV_Target { return 2.0; }";
        var chain = new ShaderLab.VariantChain
        {
            Guards = { "defined(A)", "defined(B)", "defined(C)", "defined(D)" },
            Bodies = { first, second, first, second },
        };
        var sub = new ShaderLab.SubShaderText();
        sub.Passes.Add(new ShaderLab.PassText { Chains = new List<ShaderLab.VariantChain> { chain } });

        string shader = ShaderLab.Wrap("Test/SharedVariants", "", new List<ShaderLab.SubShaderText> { sub }, new List<Property>());

        Assert.That(shader.Split(first).Length, Is.EqualTo(2));
        Assert.That(shader.Split(second).Length, Is.EqualTo(2));
        Assert.That(shader, Does.Contain("#elif defined(C)\n            #define _SHADERRIPPER_VARIANT_BODY 0")
            .And.Contain("#else\n            #define _SHADERRIPPER_VARIANT_BODY 0"));
    }

    [TestCase(1)]
    [TestCase(2)]
    public void LargeVariantChainChoosesTheSmallerStageOutput(int copies)
    {
        var chain = new ShaderLab.VariantChain();
        for (int i = 0; i < 160 * copies; i++)
        {
            chain.Guards.Add($"defined(VARIANT_{i})");
            string vertex = $"float4 vert(float4 vertex : POSITION) : SV_Position {{ return vertex + {i / 80 % 2}.0; }}";
            string fragment = $"float4 frag() : SV_Target {{ return {i % 80}.0; }}";
            chain.Bodies.Add(string.Join('\n', "#include \"UnityCG.cginc\"", vertex,
                "// " + new string('x', 160), fragment));
        }
        var sub = new ShaderLab.SubShaderText
        {
            Passes = [new ShaderLab.PassText { Chains = [chain] }],
        };

        string shader = ShaderLab.Wrap("Test/SharedStages", "", [sub], []);

        Assert.That(shader.Split("float4 vert(").Length - 1, Is.EqualTo(2));
        Assert.That(shader.Split("float4 frag(").Length - 1, Is.EqualTo(80));
        int last = 160 * copies - 1;
        Assert.That(shader, Does.Contain($"#elif defined(VARIANT_{last})\n            #define _SHADERRIPPER_VARIANT_INDEX {last}")
            .And.Contain("#else\n            #define _SHADERRIPPER_VARIANT_INDEX 0"));
        Assert.That(ShaderLab.Check(shader), Is.Empty);
    }

    [Test]
    public void WrapKeepsUnnamedAndNamedGrabPassesInOrder()
    {
        var sub = new ShaderLab.SubShaderText
        {
            Passes =
            [
                new ShaderLab.PassText { Kind = ShaderPassKind.GrabPass },
                new ShaderLab.PassText { Name = "Draw" },
                new ShaderLab.PassText { Kind = ShaderPassKind.GrabPass, GrabTextureName = "_ScreenCopy" },
                new ShaderLab.PassText { Kind = ShaderPassKind.UsePass, UsePassName = "Other/FORWARD" },
            ],
        };

        string shader = ShaderLab.Wrap("Test/Grab", "", [sub], []);

        int first = shader.IndexOf("GrabPass { }", StringComparison.Ordinal);
        int draw = shader.IndexOf("Name \"Draw\"", StringComparison.Ordinal);
        int second = shader.IndexOf("GrabPass { \"_ScreenCopy\" }", StringComparison.Ordinal);
        int use = shader.IndexOf("UsePass \"Other/FORWARD\"", StringComparison.Ordinal);
        Assert.That(first, Is.GreaterThanOrEqualTo(0));
        Assert.That(draw, Is.GreaterThan(first));
        Assert.That(second, Is.GreaterThan(draw));
        Assert.That(use, Is.GreaterThan(second));
        Assert.That(ShaderLab.Check(shader), Is.Empty);
    }

    private static Property Prop(string name, int type = 0, int dim = 0,
                                 string texture = "", float[] value = null, int flags = 0) =>
        new()
        {
            Name = name,
            Type = type,
            DefTextureDim = dim,
            DefTextureName = texture,
            DefValue = value ?? new float[4],
            Flags = flags,
        };
    [Test]
    public void AMinimalShaderIsAccepted()
    {
        const string text = """
Shader "Test/Simple"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 vert() : SV_Position { return 0; }
            float4 frag() : SV_Target { return 1; }
            ENDHLSL
        }
    }
}
""";
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    [Test]
    public void AMissingClosingBraceIsRejected()
    {
        const string text = """
Shader "Test/Broken"
{
    SubShader
    {
        Pass
        {
        }
""";
        Assert.That(ShaderLab.Check(text), Is.Not.Empty);
    }

    [Test]
    public void AnEmptyFileIsRejected()
    {
        Assert.That(ShaderLab.Check(""), Is.Not.Empty);
    }

    [Test]
    public void AMissingShaderNameIsRejected()
    {
        Assert.That(ShaderLab.Check("SubShader { Pass { } }"), Is.Not.Empty);
    }

    /// <summary>
    /// The emitter marks its own output in the header comment, and the export's
    /// "am I overwriting someone else's file" check keys off that marker.
    /// </summary>
    [Test]
    public void WrapWritesTheShaderNameAndFallback()
    {
        var text = ShaderLab.Wrap("Test/Name", "Diffuse",
            new List<ShaderLab.SubShaderText>(), new List<Property>());

        Assert.That(text, Does.Contain("Shader \"Test/Name\""));
        Assert.That(text, Does.Contain("Fallback \"Diffuse\""));
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    [Test]
    public void WrapOmitsAnEmptyFallbackRatherThanWritingAnEmptyString()
    {
        var text = ShaderLab.Wrap("Test/Name", "", new List<ShaderLab.SubShaderText>(),
            new List<Property>());

        Assert.That(text, Does.Not.Contain("Fallback \"\""));
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    [Test]
    public void WrapEmitsCustomEditorWhenTheAssetNamesOne()
    {
        var text = ShaderLab.Wrap("Test/Name", "", new List<ShaderLab.SubShaderText>(),
            new List<Property>(), "Test.Editor");

        Assert.That(text, Does.Contain("CustomEditor \"Test.Editor\""));
    }

    /// <summary>A quote inside the editor name would end the string early.</summary>
    [Test]
    public void WrapSanitisesAQuoteInTheCustomEditorName()
    {
        var text = ShaderLab.Wrap("Test/Name", "", new List<ShaderLab.SubShaderText>(),
            new List<Property>(), "Evil\"Name");

        Assert.That(text, Does.Contain("CustomEditor \"Evil_Name\""));
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    [Test]
    public void WrapKeepsPropertyAttributesAndTypes()
    {
        var props = new List<Property>
        {
            Prop("_MainTex", type: 4, dim: 2, texture: "white", flags: 0x02 | 0x04),
            Prop("_Color", type: 0, value: new[] { 1f, 0.5f, 0f, 1f }),
            Prop("_Amount", type: 2, value: new[] { 0.25f, 0f, 0f, 0f }),
        };
        props[0].Description = "Albedo";
        props[1].Description = "Tint";

        var text = ShaderLab.Wrap("Test/Props", "", new List<ShaderLab.SubShaderText>(), props);

        Assert.That(text, Does.Contain("_MainTex (\"Albedo\", 2D) = \"white\" {}"));
        Assert.That(text, Does.Contain("[PerRendererData]"));
        Assert.That(text, Does.Contain("[NoScaleOffset]"));
        Assert.That(text, Does.Contain("_Color (\"Tint\", Color) = (1, 0.5, 0, 1)"));
        Assert.That(text, Does.Contain("_Amount (\"_Amount\""));
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    [Test]
    public void WrapKeepsSerializedRangeBoundsAndDefault()
    {
        var props = new List<Property>
        {
            Prop("_Amount", type: 3, value: new[] { 1f, 0.01f, 10f, 0f }),
            Prop("_Fallback", type: 3, value: new[] { 2f, 0f, 0f, 0f }),
        };

        var text = ShaderLab.Wrap("Test/Ranges", "", new List<ShaderLab.SubShaderText>(), props);

        Assert.That(text, Does.Contain("Range(0.01, 10)) = 1"));
        Assert.That(text, Does.Contain("Range(0, 2)) = 2"));
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    [Test]
    public void CubeAndArrayTexturePropertiesUseTheirOwnKeyword()
    {
        var props = new List<Property>
        {
            Prop("_Cube", type: 4, dim: 4),
            Prop("_Array", type: 4, dim: 5),
        };

        var text = ShaderLab.Wrap("Test/Dims", "", new List<ShaderLab.SubShaderText>(), props);

        Assert.That(text, Does.Contain("_Cube (\"_Cube\", Cube)"));
        Assert.That(text, Does.Contain("_Array (\"_Array\", 2DArray)"));
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    /// <summary>
    /// A 1D property would fail Unity's import outright -- ShaderLab has no such
    /// type -- so the dimension table has to fold it into 2D.
    /// </summary>
    [Test]
    public void AnUnknownTextureDimensionFallsBackTo2D()
    {
        var props = new List<Property>
        {
            Prop("_Odd", type: 4, dim: 0),
            Prop("_Any", type: 4, dim: 1),
        };

        var text = ShaderLab.Wrap("Test/Odd", "", new List<ShaderLab.SubShaderText>(), props);

        Assert.That(text, Does.Contain("_Odd (\"_Odd\", 2D)"));
        Assert.That(text, Does.Contain("_Any (\"_Any\", 2D)"));
        Assert.That(text, Does.Not.Contain("1D"));
    }

    /// <summary>
    /// A borrowed pass is written at SubShader level, where Unity expects it.
    /// Losing it drops a whole pass from the shipped shader -- typically the
    /// shadow caster -- so the emitter has to write the line at all.
    /// </summary>
    [Test]
    public void WrapWritesUsePassAtSubShaderLevel()
    {
        var sub = new ShaderLab.SubShaderText();
        sub.UsePasses.Add("Standard/FORWARD");
        var text = ShaderLab.Wrap("Test/Borrower", "",
            new List<ShaderLab.SubShaderText> { sub }, new List<Property>());

        Assert.That(text, Does.Contain("UsePass \"Standard/FORWARD\""));
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    /// <summary>
    /// Two SubShaders each need their own copy: a SubShader that omits the line
    /// has no such pass for the quality level it selects.
    /// </summary>
    [Test]
    public void WrapWritesUsePassIntoEverySubShader()
    {
        var a = new ShaderLab.SubShaderText();
        var b = new ShaderLab.SubShaderText { LOD = 300 };
        a.UsePasses.Add("Standard/SHADOWCASTER");
        b.UsePasses.Add("Standard/SHADOWCASTER");

        var text = ShaderLab.Wrap("Test/Borrower", "",
            new List<ShaderLab.SubShaderText> { a, b }, new List<Property>());

        Assert.That(text.Split("UsePass").Length - 1, Is.EqualTo(2));
        Assert.That(ShaderLab.Check(text), Is.Empty);
    }

    /// <summary>
    /// `m_Dependencies` stores {from, to}; only one half is guaranteed to carry
    /// the slash, so the ref has to fall back rather than emit `UsePass ""`.
    /// </summary>
    [Test]
    public void DependencyRefPrefersTheQualifiedHalf()
    {
        Assert.That(new ShaderDependency { From = "FORWARD", To = "Standard/FORWARD" }.Ref,
                    Is.EqualTo("Standard/FORWARD"));
        Assert.That(new ShaderDependency { From = "Other/FORWARD", To = "FORWARD" }.Ref,
                    Is.EqualTo("Other/FORWARD"));
        Assert.That(new ShaderDependency { From = "FORWARD", To = "" }.Ref,
                    Is.EqualTo("FORWARD"));
    }
}

/// <summary>
/// The matrix-chain folder turns the instruction-level spelling of a matrix
/// product into the one <c>mul</c> (or the Unity macro) that means the same
/// thing.  It is text in, text out, so each shape can be asserted directly.
/// </summary>
[TestFixture]
public class MatrixChainTests
{
    [Test]
    public void ThreeDotsOverWorldToObjectBecomeTheMacro()
    {
        var lines = new List<string>
        {
            "u_xlat0.x = dot(v.xyz, unity_WorldToObject[0].xyz);",
            "u_xlat0.y = dot(v.xyz, unity_WorldToObject[1].xyz);",
            "u_xlat0.z = dot(v.xyz, unity_WorldToObject[2].xyz);",
        };

        var folded = MatrixChain.Fold(lines, macros: true);
        string text = string.Join('\n', folded);

        Assert.That(text, Does.Contain("UnityObjectToWorldNormal"));
        Assert.That(text, Does.Not.Contain("dot("));
    }

    [Test]
    public void TheMacroIsNotWrittenWithoutIncludesAvailable()
    {
        var lines = new List<string>
        {
            "u_xlat0.x = dot(v.xyz, unity_WorldToObject[0].xyz);",
            "u_xlat0.y = dot(v.xyz, unity_WorldToObject[1].xyz);",
            "u_xlat0.z = dot(v.xyz, unity_WorldToObject[2].xyz);",
        };

        // --programs / --self-contained have no UnityCG.cginc, so the expansion has
        // to survive: the macro would be an undefined identifier.
        var folded = MatrixChain.Fold(lines, macros: false);
        string text = string.Join('\n', folded);

        Assert.That(text, Does.Not.Contain("UnityObjectToWorldNormal"));
        Assert.That(text, Does.Contain("mul("));
    }

    [Test]
    public void FoldTextLeavesUnrelatedTextAlone()
    {
        const string text = "float4 r0 = float4(1, 2, 3, 4);\nreturn r0;";
        Assert.That(MatrixChain.FoldText(text, macros: true), Is.EqualTo(text));
    }

    [Test]
    public void FoldDoesNotConsumeADeclarationItCannotProveIsAMatrix()
    {
        // `unity_LightColor` is a real float4[8] in Unity's includes, and `mul` has
        // no overload for it -- the expansion has to stay.
        var lines = new List<string>
        {
            "float4 unity_LightColor[8];",
            "u_xlat0.x = dot(v.xyz, unity_LightColor[0].xyz);",
            "u_xlat0.y = dot(v.xyz, unity_LightColor[1].xyz);",
            "u_xlat0.z = dot(v.xyz, unity_LightColor[2].xyz);",
        };

        string text = string.Join('\n', MatrixChain.Fold(lines, macros: true));
        Assert.That(text, Does.Contain("dot("));
    }
}

/// <summary>
/// Unity's <c>ColorWriteMask</c> packs bits as Alpha=1, Blue=2, Green=4, Red=8.
/// </summary>
[TestFixture]
public class ColorMaskTests
{
    [TestCase(0f, "ColorMask 0")]
    [TestCase(1f, "ColorMask A")]
    [TestCase(2f, "ColorMask B")]
    [TestCase(4f, "ColorMask G")]
    [TestCase(8f, "ColorMask R")]
    [TestCase(14f, "ColorMask RGB")]
    [TestCase(12f, "ColorMask RG")]
    [TestCase(10f, "ColorMask RB")]
    [TestCase(9f, "ColorMask RA")]
    public void DescribeRenderStateDecodesUnityColorWriteMaskBits(float colMask, string expectedLine)
    {
        var pass = new Pass
        {
            Blends = { new BlendState { ColMask = colMask } },
        };

        var states = GameExport.DescribeRenderState(pass);

        Assert.That(states, Does.Contain(expectedLine));
    }

    [Test]
    public void DescribeRenderStateOmitsDefaultFullColorMask()
    {
        var pass = new Pass
        {
            Blends = { new BlendState { ColMask = 15f } },
        };

        var states = GameExport.DescribeRenderState(pass);

        Assert.That(states.Any(s => s.StartsWith("ColorMask")), Is.False);
    }

    [Test]
    public void DescribeRenderStatePreservesPropertyDrivenColorMask()
    {
        var pass = new Pass
        {
            Blends = { new BlendState { ColMask = 15f, ColMaskName = "_ColorMask" } },
        };

        var states = GameExport.DescribeRenderState(pass);

        Assert.That(states, Does.Contain("ColorMask [_ColorMask]"));
    }
}

