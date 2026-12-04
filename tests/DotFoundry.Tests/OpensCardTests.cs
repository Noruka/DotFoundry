using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tests.Support;
using DotFoundry.UI;

namespace DotFoundry.Tests;

/// <summary>Una lista que abre la ficha de otra tabla (<c>list.OpensCard&lt;T&gt;(campo)</c>, <c>DF0111</c>; punto 15).</summary>
public class OpensCardTests
{
    private const string Tables = """
        [Table("document")] public class Document : TableEntity { [Key, AutoIncrement, Field("no")] public int No { get; set; } }
        [Table("step")] public class Step : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [Field("document_no")] public int DocumentNo { get; set; }
            [MaxLength(20), Field("approver")] public string Approver { get; set; } = "";
            [Field("document_id")] public Guid DocumentId { get; set; }
        }
        [Page] public class DocumentCard : CardPage<Document> { protected override void Build(CardBuilder<Document> card) => card.Group("General", g => g.Field(d => d.No)); }
        [Page, Caption("Document List")] public class DocumentList : ListPage<Document> { protected override void Build(ListBuilder<Document> list) { list.Column(d => d.No); list.CardPage<DocumentCard>(); } }
        """;

    private static MetadataModel Compile(string list) => MetadataCompiler.Compile(DynamicAssembly.Compile("t.opens", Tables + list));

    [Fact]
    public void A_list_opens_the_card_of_another_table_by_a_field()
    {
        var model = Compile("""
            [Page, Caption("My Steps")] public class StepList : ListPage<Step> { protected override void Build(ListBuilder<Step> list) { list.Column(s => s.Approver); list.OpensCard<DocumentCard>(s => s.DocumentNo); } }
            """);
        var steps = model.Pages.Single(p => p.Name.EndsWith("StepList"));
        var card = model.Pages.Single(p => p.Name.EndsWith("DocumentCard"));
        Assert.Equal(card.ClrType, steps.Layout.OpensCard);
        Assert.Null(steps.Layout.CardPageType);
        // La ficha sigue siendo la de su lista: la dirección de la fila abierta es la de la lista de documentos.
        Assert.Equal("document-list/7", PageRoutes.ForKey(model, card, 7));
        Assert.Equal("document-list", PageRoutes.Slug(model, card));
        Assert.Same(model.Pages.Single(p => p.Name.EndsWith("DocumentList")), PageRoutes.ListFor(model, card));
    }

    [Theory]
    [InlineData("list.OpensCard<DocumentCard>(s => s.Approver);", "(String), but Document is opened by Int32")]
    [InlineData("list.OpensCard<DocumentList>(s => s.DocumentNo);", "not an installed CardPage")]
    [InlineData("list.CardPage<StepCard>(); list.OpensCard<DocumentCard>(s => s.DocumentNo);", "also declares CardPage")]
    public void Wrong_opens_card_is_WK0111(string declaration, string message)
    {
        var assembly = DynamicAssembly.Compile("t.opens2", Tables + $$"""
            [Page] public class StepCard : CardPage<Step> { protected override void Build(CardBuilder<Step> card) => card.Group("General", g => g.Field(s => s.Approver)); }
            [Page] public class StepList : ListPage<Step> { protected override void Build(ListBuilder<Step> list) { list.Column(s => s.Approver); {{declaration}} } }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidOpensCard, error.Code);
        Assert.Contains(message, error.Message);
    }
}
