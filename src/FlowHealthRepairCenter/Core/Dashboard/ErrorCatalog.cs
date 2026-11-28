using System;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FlowHealthRepairCenter.Core.Dashboard
{
    /// <summary>A flow error explained for people who don't read error codes.</summary>
    public sealed class ErrorExplanation
    {
        public string Title { get; set; }
        public string Explanation { get; set; }
        public string WhatToDo { get; set; }

        /// <summary>The most specific message found in the raw error (JSON unwrapped, one line).</summary>
        public string Detail { get; set; }

        /// <summary>True when the cause is a connection or sign-in problem.</summary>
        public bool IsConnectionProblem { get; set; }
    }

    /// <summary>
    /// Translates Power Automate run errors into plain language. Based on Microsoft's cloud flow
    /// error code reference; anything unknown falls back to the original message.
    /// </summary>
    public static class ErrorCatalog
    {
        private static readonly Regex Whitespace = new Regex(@"\s+", RegexOptions.Compiled);

        public static ErrorExplanation Explain(string errorCode, string errorMessage)
        {
            string innerCode;
            var detail = Unwrap(errorMessage, out innerCode);
            var code = !string.IsNullOrWhiteSpace(innerCode) && !IsGeneric(innerCode) ? innerCode : errorCode;
            var text = ((code ?? string.Empty) + " " + (errorCode ?? string.Empty) + " " + (detail ?? string.Empty)).ToLowerInvariant();

            var result = Match(code, text);
            result.Detail = detail;
            return result;
        }

        private static ErrorExplanation Match(string code, string text)
        {
            var c = (code ?? string.Empty).Trim();

            if (Is(c, "InvalidConnection", "ConnectionNotConfigured", "ConnectionAuthorizationFailed") || Has(text, "invalidconnection", "connection is not valid", "connectionauthorizationfailed", "connection reference"))
            {
                return Make("Connection problem",
                    "The connection the flow uses is broken, expired, deleted or not set.",
                    "Fix or re-authenticate the connection (Power Automate > Connections), or point the connection reference to a working connection.",
                    true);
            }

            if (Is(c, "Unauthorized") || Has(text, " 401", "(401)", "unauthorized", "token is expired", "token has expired", "aadsts"))
            {
                return Make("Sign-in expired",
                    "The connection's sign-in is no longer valid (password change, MFA, expired token or secret).",
                    "Re-authenticate the connection, or renew the app registration secret or certificate.",
                    true);
            }

            if (Is(c, "Forbidden") || Has(text, " 403", "(403)", "forbidden", "does not have permission", "insufficient privileges", "missing prv", "privilege"))
            {
                return Make("No permission",
                    "The account behind the connection isn't allowed to do this (security role, sharing, licence or a data policy).",
                    "Give the connection's account the needed permission or role, or use a connection with the right access.",
                    true);
            }

            if (Is(c, "DirectApiAuthorizationRequired") || Has(text, "directapiauthorizationrequired", "premium", "licen"))
            {
                return Make("Licence problem",
                    "A premium connector or feature is used by an account without the required licence.",
                    "Assign a Power Automate Premium (or per-flow/process) licence to the flow owner or caller.",
                    false);
            }

            if (Is(c, "WorkflowRunActionRepetitionQuotaExceeded") || Has(text, "repetition"))
            {
                return Make("Loop limit reached",
                    "An 'Apply to each' or loop processed more items than allowed.",
                    "Filter the data at the source ($filter, $top) or use Select/Filter array instead of looping.",
                    false);
            }

            if (Is(c, "TooManyRequests", "FlowRunQuotaExceeded") || Has(text, " 429", "(429)", "too many requests", "throttl", "quota", "rate limit"))
            {
                return Make("Throttled (too many requests)",
                    "The flow or connector hit a request limit. Flows throttled for 14 days in a row are turned off by Power Automate.",
                    "Add a delay or retry policy, reduce loops and polling, or move the flow to a higher licence.",
                    false);
            }

            if (Is(c, "ActionTimedOut", "OperationTimedOut", "GatewayTimeout", "Timeout") || Has(text, "timed out", "timeout", " 504"))
            {
                return Make("Timed out",
                    "An action or a wait (approval, webhook, delay) took too long.",
                    "Raise the action's timeout, process less data per run, or handle the timeout branch.",
                    false);
            }

            if (Is(c, "NotFound") || Has(text, " 404", "(404)", "not found", "does not exist", "doesn't exist"))
            {
                return Make("Item not found",
                    "The record, file, list or resource the flow looks for doesn't exist (deleted, renamed or wrong id).",
                    "Check that the item exists and replace hard-coded ids with lookups.",
                    false);
            }

            if (Is(c, "BadRequest") || Has(text, " 400", "(400)", "bad request", "badrequest"))
            {
                return Make("Invalid data sent",
                    "The flow sent data the target system rejected (missing field, wrong format, value too long).",
                    "Open the run, compare the failing action's inputs with what the system expects.",
                    false);
            }

            if (Is(c, "ExpressionEvaluationFailed", "InvalidTemplate", "ContentConversionFailed") || Has(text, "expression", "invalidtemplate", "unable to process template", "conversion"))
            {
                return Make("Expression error",
                    "A formula in the flow got a value it didn't expect (often empty or the wrong type).",
                    "Add null checks (coalesce, empty) or type conversions to the failing expression.",
                    false);
            }

            if (Has(text, " 502", " 503", "bad gateway", "service unavailable", "temporarily"))
            {
                return Make("Service temporarily unavailable",
                    "The target service or gateway didn't respond. Usually temporary.",
                    "Turn on the retry policy for the action; if it keeps happening check the service or on-premises gateway.",
                    false);
            }

            if (Is(c, "ActionFailed", "ActionBranchingConditionNotSatisfied") || Has(text, "no dependent actions succeeded", "actionfailed"))
            {
                return Make("A step failed",
                    "One of the steps in the flow failed; this message is only the summary. The real reason is on the failed step.",
                    "Open the run in Power Automate and look at the red step for the actual error.",
                    false);
            }

            if (Has(text, "terminate", "terminated"))
            {
                return Make("Stopped by the flow itself",
                    "The flow reached a 'Terminate' step set to Failed (a business rule decided to stop).",
                    "Check the condition before the Terminate step; this may be expected.",
                    false);
            }

            return Make("Run failed",
                "The run failed with an error that isn't in the catalog.",
                "Open the run in Power Automate to see the failed step and its message.",
                false);
        }

        /// <summary>
        /// FlowRun error messages are often JSON such as {"code":"ActionFailed","message":"..."},
        /// sometimes nested. Returns the innermost message, on one line.
        /// </summary>
        public static string Unwrap(string raw, out string innerCode)
        {
            innerCode = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return raw;
            }

            var current = raw.Trim();
            for (var depth = 0; depth < 4; depth++)
            {
                var start = current.IndexOf('{');
                if (start < 0)
                {
                    break;
                }

                JObject json;
                try
                {
                    json = JObject.Parse(current.Substring(start));
                }
                catch (JsonException)
                {
                    break;
                }

                var error = json["error"] as JObject ?? json;
                var code = Str(error["code"]);
                var message = Str(error["message"]);
                if (!string.IsNullOrEmpty(code))
                {
                    innerCode = code;
                }

                if (string.IsNullOrEmpty(message))
                {
                    break;
                }

                current = message.Trim();
            }

            var single = Whitespace.Replace(current, " ").Trim();
            return single.Length <= 400 ? single : single.Substring(0, 400) + "...";
        }

        private static bool IsGeneric(string code)
        {
            return string.Equals(code, "ActionFailed", StringComparison.OrdinalIgnoreCase);
        }

        private static bool Is(string code, params string[] candidates)
        {
            foreach (var candidate in candidates)
            {
                if (string.Equals(code, candidate, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool Has(string text, params string[] fragments)
        {
            foreach (var fragment in fragments)
            {
                if (text.IndexOf(fragment, StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        private static string Str(JToken token)
        {
            return token != null && token.Type == JTokenType.String ? (string)token : null;
        }

        private static ErrorExplanation Make(string title, string explanation, string whatToDo, bool connection)
        {
            return new ErrorExplanation { Title = title, Explanation = explanation, WhatToDo = whatToDo, IsConnectionProblem = connection };
        }
    }
}
