using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Wire;
using Vidar.Host.Persistence;

namespace Vidar.Host.Actors;

public sealed class ThresholdEvaluatorActor : ReceiveActor
{
    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly IActorRef _mediator;
    private readonly IThresholdEventLogRepository _eventLogRepo;
    private readonly List<ThresholdRule> _rules = [];
    private readonly Dictionary<(Guid DeviceId, string CapabilityKey), CapabilityValue> _previousValues = new();
    private readonly HashSet<Guid> _triggeredRules = [];

    public static Props Props(IThresholdRuleRepository ruleRepo, IThresholdEventLogRepository eventLogRepo) =>
        Akka.Actor.Props.Create(() => new ThresholdEvaluatorActor(ruleRepo, eventLogRepo));

    public ThresholdEvaluatorActor(IThresholdRuleRepository ruleRepo, IThresholdEventLogRepository eventLogRepo)
    {
        _eventLogRepo = eventLogRepo;
        _mediator = DistributedPubSub.Get(Context.System).Mediator;

        Receive<DeviceStateChanged>(OnStateChanged);

        Receive<AddThresholdRule>(msg =>
        {
            _rules.Add(msg.Rule);
            _ = ruleRepo.UpsertAsync(msg.Rule);
        });

        Receive<UpdateThresholdRule>(msg =>
        {
            _rules.RemoveAll(r => r.Id == msg.Rule.Id);
            _triggeredRules.Remove(msg.Rule.Id);
            _rules.Add(msg.Rule);
            _ = ruleRepo.UpsertAsync(msg.Rule);
        });

        Receive<RemoveThresholdRule>(msg =>
        {
            _rules.RemoveAll(r => r.Id == msg.RuleId);
            _triggeredRules.Remove(msg.RuleId);
            _ = ruleRepo.DeleteAsync(msg.RuleId);
        });

        Receive<GetAllThresholdRules>(_ =>
        {
            Sender.Tell(new AllThresholdRulesResponse(new List<ThresholdRule>(_rules)));
        });

        Receive<RulesLoaded>(msg =>
        {
            _rules.AddRange(msg.Rules);
            _log.Info("Loaded {Count} threshold rules", msg.Rules.Count);
        });

        _ = LoadRulesAsync(ruleRepo);
    }

    protected override void PreStart()
    {
        base.PreStart();
        _mediator.Tell(new Subscribe("device-state-changes", Self));
    }

    private async Task LoadRulesAsync(IThresholdRuleRepository ruleRepo)
    {
        var rules = await ruleRepo.GetAllAsync();
        Self.Tell(new RulesLoaded(rules));
    }

    private void OnStateChanged(DeviceStateChanged msg)
    {
        foreach (var rule in _rules)
        {
            if (!rule.Enabled) continue;
            if (rule.DeviceId != msg.DeviceId) continue;
            if (rule.CapabilityKey != msg.CapabilityKey) continue;

            var key = (msg.DeviceId, msg.CapabilityKey);
            _previousValues.TryGetValue(key, out var previousValue);
            var hasPrevious = _previousValues.ContainsKey(key);

            var conditionMet = Evaluate(rule, msg.Value, previousValue, hasPrevious, out var currentNumeric);
            var isTriggered = _triggeredRules.Contains(rule.Id);

            if (IsEdgeTriggered(rule.Operator))
            {
                if (conditionMet && !isTriggered)
                {
                    _triggeredRules.Add(rule.Id);
                    FireEvent(rule, msg, currentNumeric);
                }
                else if (isTriggered && ShouldReset(rule, currentNumeric, conditionMet))
                {
                    _triggeredRules.Remove(rule.Id);
                }
            }
            else if (conditionMet)
            {
                FireEvent(rule, msg, currentNumeric);
            }

            _previousValues[key] = msg.Value;
        }
    }

    private static bool IsEdgeTriggered(ThresholdOperator op) => op is
        ThresholdOperator.GreaterThan or
        ThresholdOperator.LessThan or
        ThresholdOperator.GreaterThanOrEqual or
        ThresholdOperator.LessThanOrEqual or
        ThresholdOperator.Equals or
        ThresholdOperator.NotEquals;

    private static bool ShouldReset(ThresholdRule rule, double currentNumeric, bool conditionStillMet)
    {
        if (rule.ResetValue is not { } resetValue)
            return !conditionStillMet;

        return rule.Operator switch
        {
            ThresholdOperator.GreaterThan or ThresholdOperator.GreaterThanOrEqual => currentNumeric <= resetValue,
            ThresholdOperator.LessThan or ThresholdOperator.LessThanOrEqual => currentNumeric >= resetValue,
            _ => !conditionStillMet
        };
    }

    private void FireEvent(ThresholdRule rule, DeviceStateChanged msg, double currentNumeric)
    {
        var evt = new ThresholdEvent(
            rule.Id, rule.Name, rule.EventName,
            msg.DeviceId, msg.CapabilityKey,
            currentNumeric, rule.Value, rule.Operator,
            DateTimeOffset.UtcNow);

        _mediator.Tell(new Publish("threshold-events", evt));

        var logEntry = new ThresholdEventLog
        {
            Id = Guid.NewGuid(),
            RuleId = rule.Id,
            RuleName = rule.Name,
            EventName = rule.EventName,
            DeviceId = msg.DeviceId,
            CapabilityKey = msg.CapabilityKey,
            CurrentValue = currentNumeric,
            ThresholdValue = rule.Value,
            StringValue = rule.StringValue,
            Operator = rule.Operator,
            FiredAt = evt.FiredAt
        };
        _ = _eventLogRepo.InsertAsync(logEntry);

        _log.Info("Threshold event fired: {EventName} (rule={RuleName}, value={Value}, threshold={Threshold})",
            evt.EventName, evt.RuleName, currentNumeric, rule.Value);
    }

    private static bool Evaluate(ThresholdRule rule, CapabilityValue currentValue, CapabilityValue? previousValue, bool hasPrevious, out double currentNumeric)
    {
        currentNumeric = 0;

        return rule.Operator switch
        {
            // Numeric operators
            ThresholdOperator.GreaterThan or
            ThresholdOperator.LessThan or
            ThresholdOperator.GreaterThanOrEqual or
            ThresholdOperator.LessThanOrEqual or
            ThresholdOperator.CrossesAbove or
            ThresholdOperator.CrossesBelow =>
                TryConvertToDouble(currentValue, out currentNumeric) &&
                EvaluateNumeric(rule.Operator, currentNumeric, rule.Value,
                    hasPrevious && TryConvertToDouble(previousValue!, out var prev) ? prev : 0.0, hasPrevious),

            // Boolean operators
            ThresholdOperator.BecomesTrue => EvaluateBoolean(currentValue, previousValue, hasPrevious, true),
            ThresholdOperator.BecomesFalse => EvaluateBoolean(currentValue, previousValue, hasPrevious, false),
            ThresholdOperator.Changes => EvaluateChanges(currentValue, previousValue, hasPrevious),

            // String operators
            ThresholdOperator.Equals => EvaluateStringEquals(currentValue, rule.StringValue, negate: false),
            ThresholdOperator.NotEquals => EvaluateStringEquals(currentValue, rule.StringValue, negate: true),

            _ => false
        };
    }

    private static bool EvaluateNumeric(ThresholdOperator op, double current, double threshold, double previous, bool hasPrevious)
    {
        return op switch
        {
            ThresholdOperator.GreaterThan => current > threshold,
            ThresholdOperator.LessThan => current < threshold,
            ThresholdOperator.GreaterThanOrEqual => current >= threshold,
            ThresholdOperator.LessThanOrEqual => current <= threshold,
            ThresholdOperator.CrossesAbove => hasPrevious && previous <= threshold && current > threshold,
            ThresholdOperator.CrossesBelow => hasPrevious && previous >= threshold && current < threshold,
            _ => false
        };
    }

    private static bool EvaluateBoolean(CapabilityValue currentValue, CapabilityValue? previousValue, bool hasPrevious, bool targetState)
    {
        if (!TryConvertToBool(currentValue, out var current)) return false;
        if (!hasPrevious) return current == targetState;
        if (!TryConvertToBool(previousValue!, out var previous)) return current == targetState;
        return current == targetState && previous != targetState;
    }

    // By content: an object or list value only counts as changed when a field or item differs.
    private static bool EvaluateChanges(CapabilityValue currentValue, CapabilityValue? previousValue, bool hasPrevious)
    {
        if (!hasPrevious) return false;
        return !currentValue.Equals(previousValue);
    }

    private static bool EvaluateStringEquals(CapabilityValue currentValue, string? expected, bool negate)
    {
        // The text of the plain value, exactly as it was compared before values were typed.
        var current = currentValue.ToObject()?.ToString();
        var match = string.Equals(current, expected, StringComparison.OrdinalIgnoreCase);
        return negate ? !match : match;
    }

    // A number is itself, a boolean is 1 or 0, a text converts when it reads as a number and no
    // value counts as 0; an object or a list has no numeric reading.
    private static bool TryConvertToDouble(CapabilityValue value, out double result)
    {
        if (value.TryGetNumber(out result)) return true;
        if (value.TryGetBoolean(out var flag)) { result = flag ? 1 : 0; return true; }
        if (value.TryGetText(out var text)) return double.TryParse(text, out result);
        result = 0;
        return value.IsNone;
    }

    private static bool TryConvertToBool(CapabilityValue value, out bool result)
    {
        if (value.TryGetBoolean(out result)) return true;
        if (value.TryGetText(out var text) && bool.TryParse(text, out var parsed)) { result = parsed; return true; }
        if (TryConvertToDouble(value, out var d)) { result = d != 0; return true; }
        return false;
    }

    private sealed record RulesLoaded(List<ThresholdRule> Rules);
}
