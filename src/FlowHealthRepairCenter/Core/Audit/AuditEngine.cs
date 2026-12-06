using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Audit.Rules;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Audit
{
    public sealed class AuditEngine
    {
        private readonly IReadOnlyList<IAuditRule> _rules;

        public AuditEngine(IEnumerable<IAuditRule> rules)
        {
            if (rules == null)
            {
                throw new ArgumentNullException("rules");
            }

            _rules = rules.ToList();
        }

        public IReadOnlyList<IAuditRule> Rules
        {
            get { return _rules; }
        }

        /// <summary>The rule set shipped with v0.1.</summary>
        public static AuditEngine CreateDefault()
        {
            return new AuditEngine(new IAuditRule[]
            {
                new MissingConnectionReferenceRule(),
                new UnboundConnectionReferenceRule(),
                new ConnectorMismatchRule(),
                new FlowStateRule(),
                new OwnerRule(),
                new UnusedConnectionReferenceRule(),
                new DefinitionParseRule(),
                new EmbeddedConnectionRule(),
                new InactiveConnectionReferenceRule(),
                new UnclassifiedConnectorEntryRule(),
                new ConnectionUnusableRule(),
                new ConnectionNotVerifiableRule(),
                new MissingTriggerRegistrationRule(),
                new TriggerOwnerDisabledRule(),
                new TriggerOwnerUnlicensedRule(),
                new DuplicateTriggerRegistrationRule(),
                new TriggerScopeUserRule(),
                new TriggerConditionAlwaysFalseRule(),
                new OwnerNotLicensedRule()
            });
        }

        public IReadOnlyList<AuditFinding> Run(AuditContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            var findings = new List<AuditFinding>();

            foreach (var rule in _rules)
            {
                try
                {
                    findings.AddRange(rule.Evaluate(context) ?? Enumerable.Empty<AuditFinding>());
                }
                catch (Exception ex)
                {
                    // A broken rule must not hide the results of the other rules,
                    // and must not be silently ignored either.
                    var failure = new AuditFinding
                    {
                        RuleId = rule.RuleId,
                        Severity = Severity.Unknown,
                        Status = FindingStatus.NotChecked,
                        Title = "Rule could not be evaluated",
                        Description = string.Format("Rule {0} ({1}) failed: {2}", rule.RuleId, rule.Title, ex.Message),
                        RecommendedAction = "Report this as a bug with the exported log."
                    };
                    failure.Evidence["exceptionType"] = ex.GetType().FullName;
                    findings.Add(failure);
                }
            }

            // De-duplicate on the stable id (e.g. two definition keys pointing at the same missing reference).
            return findings
                .GroupBy(f => f.FindingId)
                .Select(g => g.First())
                .OrderByDescending(f => f.Severity)
                .ThenBy(f => f.FlowName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.RuleId, StringComparer.Ordinal)
                .ToList();
        }
    }
}
