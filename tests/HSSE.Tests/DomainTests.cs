using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services.Documents;

namespace HSSE.Tests;

public sealed class DocumentWorkflowTests
{
    [Fact]
    public void Happy_path_goes_from_draft_to_published()
    {
        var status = DocumentStatus.Draft;
        status = DocumentWorkflow.Apply(status, WorkflowAction.Submit);
        Assert.Equal(DocumentStatus.Submitted, status);
        status = DocumentWorkflow.Apply(status, WorkflowAction.StartLineValidation);
        status = DocumentWorkflow.Apply(status, WorkflowAction.Approve);
        Assert.Equal(DocumentStatus.HsseReview, status);
        status = DocumentWorkflow.Apply(status, WorkflowAction.Approve);
        Assert.Equal(DocumentStatus.FinalApproval, status);
        status = DocumentWorkflow.Apply(status, WorkflowAction.Approve);
        Assert.Equal(DocumentStatus.Published, status);
        Assert.Equal(DocumentStatus.Obsolete, DocumentWorkflow.Apply(status, WorkflowAction.MakeObsolete));
    }

    [Theory]
    [InlineData(DocumentStatus.Submitted)]
    [InlineData(DocumentStatus.LineValidation)]
    [InlineData(DocumentStatus.HsseReview)]
    [InlineData(DocumentStatus.FinalApproval)]
    public void Every_review_stage_can_send_back_or_reject(DocumentStatus stage)
    {
        Assert.Equal(DocumentStatus.ChangesRequested, DocumentWorkflow.Apply(stage, WorkflowAction.RequestChanges));
        Assert.Equal(DocumentStatus.Rejected, DocumentWorkflow.Apply(stage, WorkflowAction.Reject));
    }

    [Fact]
    public void Changes_requested_can_be_resubmitted()
    {
        Assert.Equal(DocumentStatus.Submitted, DocumentWorkflow.Apply(DocumentStatus.ChangesRequested, WorkflowAction.Submit));
    }

    [Theory]
    [InlineData(DocumentStatus.Draft, WorkflowAction.Approve)]
    [InlineData(DocumentStatus.Published, WorkflowAction.Submit)]
    [InlineData(DocumentStatus.HsseReview, WorkflowAction.Submit)]
    [InlineData(DocumentStatus.Rejected, WorkflowAction.Approve)]
    [InlineData(DocumentStatus.Archived, WorkflowAction.Publish)]
    public void Forbidden_transitions_throw_a_readable_error(DocumentStatus from, WorkflowAction action)
    {
        var error = Assert.Throws<WorkflowException>(() => DocumentWorkflow.Apply(from, action));
        Assert.Contains(Labels.Status(from), error.Message, StringComparison.Ordinal);
        Assert.False(DocumentWorkflow.CanApply(from, action));
    }

    [Fact]
    public void Refusals_require_a_comment()
    {
        Assert.True(DocumentWorkflow.RequiresComment(WorkflowAction.RequestChanges));
        Assert.True(DocumentWorkflow.RequiresComment(WorkflowAction.Reject));
        Assert.False(DocumentWorkflow.RequiresComment(WorkflowAction.Approve));
    }

    [Fact]
    public void Business_days_skip_the_weekend()
    {
        var friday = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc), BusinessDays.Add(friday, 3));
    }
}

public sealed class InfrastructureTests
{
    [Fact]
    public void Render_database_url_becomes_an_npgsql_connection_string()
    {
        var cs = DatabaseSetup.PostgresUrlToConnectionString("postgres://docuflow:p%40ss@dpg-abc.oregon-postgres.render.com/docuflow_db");
        Assert.Contains("Host=dpg-abc.oregon-postgres.render.com", cs, StringComparison.Ordinal);
        Assert.Contains("Port=5432", cs, StringComparison.Ordinal);
        Assert.Contains("Username=docuflow", cs, StringComparison.Ordinal);
        Assert.Contains("Password=p@ss", cs, StringComparison.Ordinal);
        Assert.Contains("Database=docuflow_db", cs, StringComparison.Ordinal);
        Assert.Contains("SSL Mode=Require", cs, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_database_url_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => DatabaseSetup.PostgresUrlToConnectionString("mysql://x@y/z"));
    }

    [Fact]
    public void Codification_follows_the_dp_world_pattern()
    {
        Assert.Equal("DPW-DKR-HSSE-PRO-012", CodificationService.Format("DPW-DKR", "HSSE", "PRO", 12));
        Assert.Equal("DPW-DKR-OPS-INS-0007", CodificationService.Format("DPW-DKR", "OPS", "INS", 7, 4));
    }

    [Fact]
    public void Content_hash_is_stable_and_detects_any_change()
    {
        List<DocumentVersionSection> Sections(string html) =>
        [
            new() { Key = "objet", Title = "Objet", Html = "<p>But</p>", SortOrder = 1 },
            new() { Key = "deroulement", Title = "Déroulement", Html = html, SortOrder = 2 },
        ];

        var a = ContentHash.Compute(Sections("<ol><li>Étape</li></ol>"));
        var b = ContentHash.Compute(Sections("<ol><li>Étape</li></ol>").AsEnumerable().Reverse());
        var c = ContentHash.Compute(Sections("<ol><li>Étape.</li></ol>"));

        Assert.Equal(64, a.Length);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Dakar_time_formats_in_french()
    {
        var utc = new DateTime(2026, 10, 12, 9, 0, 0, DateTimeKind.Utc);
        Assert.Equal("lun. 12 oct.", DakarTime.ShortDay(utc));
        Assert.Equal("hier", DakarTime.Relative(utc, utc.AddHours(30)));
    }
}
