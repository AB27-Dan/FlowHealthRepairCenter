using System.Collections.Generic;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Audit
{
    /// <summary>
    /// One independent diagnostic. Rules are pure functions of <see cref="AuditContext"/>:
    /// they must not modify the context and must not call any service.
    /// </summary>
    public interface IAuditRule
    {
        string RuleId { get; }
        string Title { get; }
        IEnumerable<AuditFinding> Evaluate(AuditContext context);
    }
}
