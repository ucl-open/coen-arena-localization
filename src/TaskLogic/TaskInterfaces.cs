using CoenRigs.Core;
using CoenRigs.Trials;
using System.Collections.Generic;
using System.Linq;

// The generated task types (UclOpenCoenArenaLocalizationTask.Generated.cs) as lib-coen-rigs' trial-condition code reads them.
namespace UclOpenCoenArenaLocalizationTask
{
    /// <summary>The task file's curriculum block, checked by CoenRigs.Core CurriculumCheck.</summary>
    partial class Curriculum : ICurriculum
    {
    }

    /// <summary>One of the task's trialConditions, built by CoenRigs.Trials TrialConditions.</summary>
    partial class TrialCondition : ITrialCondition
    {
    }

    /// <summary>The task's parameters, whose trials are drawn from its trialConditions; this task has no optogenetics.</summary>
    partial class UclOpenCoenArenaLocalizationTaskParameters : IConditionedTask
    {
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions == null ? null : TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return Curriculum; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return false; } }
    }
}
