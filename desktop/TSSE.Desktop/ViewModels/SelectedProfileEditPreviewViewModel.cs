using System.Collections.ObjectModel;
using System.Globalization;
using TSSE.Core.Editing;
using TSSE.Desktop.Services;
using TSSE.GameAdapters.Editing;
using TSSE.Savegames.Diagnostics;

namespace TSSE.Desktop.ViewModels;

/// <summary>
/// Edits a manually selected, unwrapped text-SII profile in memory only.
/// It deliberately has no file, export, or ScsC serialization capability.
/// </summary>
public sealed class SelectedProfileEditPreviewViewModel : ObservableObject
{
    private readonly IUiTextCatalog _text;
    private LegacyProfilePreview? _session;
    private bool _hasInspection;
    private string _status;
    private string _balanceInput = string.Empty;
    private string _experienceInput = string.Empty;
    private string _coachExperienceInput = string.Empty;
    private string _message;

    public SelectedProfileEditPreviewViewModel(IUiTextCatalog text)
    {
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _status = _text.Get("selectedProfile.none");
        _message = _text.Get("selectedProfile.ready");
        ActionCommand = new RelayCommand<string>(Execute);
        CoachSkills = new ObservableCollection<CoachSkillEditPreviewViewModel>();
        CareerSkills = new ObservableCollection<ProfileSkillEditPreviewViewModel>();
    }

    public RelayCommand<string> ActionCommand { get; }
    public ObservableCollection<CoachSkillEditPreviewViewModel> CoachSkills { get; }
    public ObservableCollection<ProfileSkillEditPreviewViewModel> CareerSkills { get; }
    public bool HasInspection { get => _hasInspection; private set => SetProperty(ref _hasInspection, value); }
    public bool IsEditable => _session is not null;
    public bool IsDirty => _session?.IsDirty == true;
    public bool CanUndo => _session?.CanUndo == true;
    public bool CanRedo => _session?.CanRedo == true;
    public bool HasCoachExperience => _session?.Current.CoachExperience is not null;
    public bool HasCoachSkills => CoachSkills.Count != 0;
    public bool IsNoCoachSkills => !HasCoachSkills;
    public bool HasCareerSkills => CareerSkills.Count != 0;
    public bool IsNoCareerSkills => !HasCareerSkills;
    public string Heading => _text.Get("selectedProfile.heading");
    public string Description => _text.Get("selectedProfile.description");
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string BalanceLabel => _text.Get("selectedProfile.balance");
    public string ExperienceLabel => _text.Get("selectedProfile.experience");
    public string CoachExperienceLabel => _text.Get("selectedProfile.coachExperience");
    public string CoachSkillsLabel => _text.Get("selectedProfile.coachSkills");
    public string CoachSkillsNote => _text.Get("selectedProfile.coachSkillsNote");
    public string NoCoachSkills => _text.Get("selectedProfile.noCoachSkills");
    public string CareerSkillsLabel => _text.Get("selectedProfile.careerSkills");
    public string CareerSkillsNote => _text.Get("selectedProfile.careerSkillsNote");
    public string NoCareerSkills => _text.Get("selectedProfile.noCareerSkills");
    public string UndoLabel => _text.Get("profileDemo.undo");
    public string RedoLabel => _text.Get("profileDemo.redo");
    public string ClearLabel => _text.Get("selectedProfile.clear");
    public string ApplyLabel => _text.Get("profileDemo.apply");
    public string ChangesLabel => _text.Get("editor.changes");
    public string NoChangesLabel => _text.Get("editor.noChanges");
    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public string BalanceInput { get => _balanceInput; set => SetProperty(ref _balanceInput, value ?? string.Empty); }
    public string ExperienceInput { get => _experienceInput; set => SetProperty(ref _experienceInput, value ?? string.Empty); }
    public string CoachExperienceInput { get => _coachExperienceInput; set => SetProperty(ref _coachExperienceInput, value ?? string.Empty); }
    public string ChangeSummary => _session is null || _session.Changes.Count == 0
        ? NoChangesLabel
        : string.Join(Environment.NewLine, _session.Changes.Select(change =>
            $"{change.BlockType} : {change.BlockId} / {change.FieldName}: {change.OriginalValue} → {change.CurrentValue}"));

    /// <summary>Loads an already-decoded manual selection; unauthenticated or transformed containers are rejected.</summary>
    public void Load(SiiDecodedSave decoded)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        Clear();
        HasInspection = true;

        if (decoded.ContainerAuthenticationUnverified)
        {
            Status = _text.Get("selectedProfile.blockedScsc");
            return;
        }
        if (decoded.ThreeNkDecoded || decoded.Format != SiiPayloadFormat.Text || decoded.TextDocument is null)
        {
            Status = _text.Get("selectedProfile.blockedFormat");
            return;
        }

        try
        {
            var economies = decoded.TextDocument.Blocks.Where(block => block.Type == "economy").ToArray();
            if (economies.Length != 1 || string.IsNullOrWhiteSpace(economies[0].Id))
                throw new InvalidDataException("The selected profile economy block is missing or ambiguous.");

            _ = LegacyProfileReadInspector.InspectText(decoded.TextDocument);
            _session = new LegacyProfilePreview(decoded.TextDocument, economies[0].Id!);
            PopulateCareerSkills(economies[0]);
            PopulateCoachSkills(economies[0]);
            Status = _text.Get("selectedProfile.loaded");
            Message = _text.Get("selectedProfile.ready");
            RefreshValues();
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or FormatException)
        {
            _session = null;
            CareerSkills.Clear();
            CoachSkills.Clear();
            Status = _text.Get("selectedProfile.unavailable");
        }

        NotifyState();
    }

    public void Clear()
    {
        _session = null;
        CareerSkills.Clear();
        CoachSkills.Clear();
        BalanceInput = string.Empty;
        ExperienceInput = string.Empty;
        CoachExperienceInput = string.Empty;
        Status = _text.Get("selectedProfile.none");
        Message = _text.Get("selectedProfile.ready");
        HasInspection = false;
        NotifyState();
    }

    public void ReportUnavailable()
    {
        Clear();
        HasInspection = true;
        Status = _text.Get("selectedProfile.unavailable");
        NotifyState();
    }

    private void PopulateCoachSkills(TSSE.Savegames.Syntax.SiiBlock economy)
    {
        CoachSkills.Clear();
        foreach (string name in LegacyCoachSkillCatalog.FieldNames)
        {
            TSSE.Savegames.Syntax.SiiField[] fields = economy.Fields.Where(field => field.Name == name).ToArray();
            if (fields.Length == 0) continue;

            bool editable = fields.Length == 1 &&
                byte.TryParse(fields[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out byte rank) &&
                rank <= LegacyCoachSkillCatalog.MaximumRank;
            CoachSkills.Add(new CoachSkillEditPreviewViewModel(
                name,
                editable ? fields[0].Value : _text.Get("selectedProfile.coachSkillUnavailable"),
                editable,
                _text.Get("selectedProfile.coachSkillApply"),
                _text,
                Execute));
        }
    }

    private void PopulateCareerSkills(TSSE.Savegames.Syntax.SiiBlock economy)
    {
        CareerSkills.Clear();
        foreach (string name in LegacyProfileSkillCatalog.FieldNames)
        {
            TSSE.Savegames.Syntax.SiiField[] fields = economy.Fields.Where(field => field.Name == name).ToArray();
            if (fields.Length == 0) continue;

            bool editable = fields.Length == 1 &&
                byte.TryParse(fields[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out byte rank) &&
                rank <= LegacyProfileSkillCatalog.MaximumRank(name);
            CareerSkills.Add(new ProfileSkillEditPreviewViewModel(
                name,
                editable ? fields[0].Value : _text.Get("selectedProfile.skillUnavailable"),
                editable,
                _text.Get("selectedProfile.skillApply"),
                _text.Get(editable ? "selectedProfile.skillCandidate" : "selectedProfile.skillUnavailableStatus"),
                "career-skill:",
                Execute));
        }
    }

    private void Execute(string action)
    {
        if (action == "clear")
        {
            Clear();
            return;
        }
        if (_session is null) return;
        try
        {
            ProfileValues current = _session.Current;
            bool changed = action switch
            {
                "balance" when long.TryParse(BalanceInput, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long balance)
                    => Apply(current with { Balance = balance }),
                "experience" when uint.TryParse(ExperienceInput, NumberStyles.None, CultureInfo.InvariantCulture, out uint experience) && experience != uint.MaxValue
                    => Apply(current with { Experience = experience }),
                "coach-experience" when current.CoachExperience is not null &&
                    int.TryParse(CoachExperienceInput, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int coachExperience)
                    => Apply(current with { CoachExperience = coachExperience }),
                "undo" => _session.Undo(),
                "redo" => _session.Redo(),
                _ when action.StartsWith("coach-skill:", StringComparison.Ordinal)
                    => ApplyCoachSkill(action[12..]),
                _ when action.StartsWith("career-skill:", StringComparison.Ordinal)
                    => ApplyCareerSkill(action[13..]),
                _ => false
            };

            Message = _text.Get(changed ? "selectedProfile.changed" : "selectedProfile.invalid");
            if (changed) RefreshValues();
        }
        catch (EditHistoryLimitException)
        {
            Message = _text.Get("editor.historyLimit");
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            Message = _text.Get("selectedProfile.invalid");
        }
        NotifyState();
    }

    private bool Apply(ProfileValues values)
    {
        _session!.Apply(values);
        return true;
    }

    private bool ApplyCoachSkill(string name)
    {
        CoachSkillEditPreviewViewModel? row = CoachSkills.SingleOrDefault(item => item.FieldName == name && item.IsEditable);
        if (row is null || !byte.TryParse(row.ValueInput, NumberStyles.None, CultureInfo.InvariantCulture, out byte value) ||
            value > LegacyCoachSkillCatalog.MaximumRank)
            return false;
        _session!.SetCoachSkill(name, value);
        return true;
    }

    private bool ApplyCareerSkill(string name)
    {
        ProfileSkillEditPreviewViewModel? row = CareerSkills.SingleOrDefault(item => item.FieldName == name && item.IsEditable);
        if (row is null || !byte.TryParse(row.ValueInput, NumberStyles.None, CultureInfo.InvariantCulture, out byte value) ||
            value > LegacyProfileSkillCatalog.MaximumRank(name))
            return false;
        _session!.SetSkill(name, value);
        return true;
    }

    private void RefreshValues()
    {
        if (_session is null) return;
        ProfileValues current = _session.Current;
        BalanceInput = current.Balance.ToString(CultureInfo.InvariantCulture);
        ExperienceInput = current.Experience.ToString(CultureInfo.InvariantCulture);
        CoachExperienceInput = current.CoachExperience?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        foreach (ProfileSkillEditPreviewViewModel row in CareerSkills.Where(item => item.IsEditable))
            row.ValueInput = _session.GetSkill(row.FieldName).ToString(CultureInfo.InvariantCulture);
        foreach (CoachSkillEditPreviewViewModel row in CoachSkills.Where(item => item.IsEditable))
            row.ValueInput = _session.GetCoachSkill(row.FieldName).ToString(CultureInfo.InvariantCulture);
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(HasCoachExperience));
        OnPropertyChanged(nameof(HasCoachSkills));
        OnPropertyChanged(nameof(IsNoCoachSkills));
        OnPropertyChanged(nameof(HasCareerSkills));
        OnPropertyChanged(nameof(IsNoCareerSkills));
        OnPropertyChanged(nameof(ChangeSummary));
    }
}

public class ProfileSkillEditPreviewViewModel : ObservableObject
{
    private readonly Action<string> _execute;
    private readonly string _actionPrefix;
    private string _valueInput;

    internal ProfileSkillEditPreviewViewModel(
        string fieldName,
        string valueInput,
        bool isEditable,
        string applyLabel,
        string status,
        string actionPrefix,
        Action<string> execute)
    {
        FieldName = fieldName;
        _valueInput = valueInput;
        IsEditable = isEditable;
        ApplyLabel = applyLabel;
        Status = status;
        _actionPrefix = actionPrefix;
        _execute = execute;
        ActionCommand = new RelayCommand<string>(_ => _execute(_actionPrefix + FieldName));
    }

    public string FieldName { get; }
    public bool IsEditable { get; }
    public string Status { get; }
    public string ApplyLabel { get; }
    public RelayCommand<string> ActionCommand { get; }
    public string ValueInput { get => _valueInput; set => SetProperty(ref _valueInput, value ?? string.Empty); }
}

public sealed class CoachSkillEditPreviewViewModel : ProfileSkillEditPreviewViewModel
{
    internal CoachSkillEditPreviewViewModel(
        string fieldName,
        string valueInput,
        bool isEditable,
        string applyLabel,
        IUiTextCatalog text,
        Action<string> execute)
        : base(
            fieldName,
            valueInput,
            isEditable,
            applyLabel,
            text.Get(isEditable ? "selectedProfile.coachSkillCandidate" : "selectedProfile.coachSkillUnavailable"),
            "coach-skill:",
            execute)
    {
    }
}
