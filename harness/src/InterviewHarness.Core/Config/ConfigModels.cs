using System.Collections.Generic;
using System.Linq;

namespace InterviewHarness.Config
{
    /// <summary>harness/config/settings.yaml</summary>
    public class Settings
    {
        /// <summary>Modello Google Gemini, es. gemini-3.8-flash.</summary>
        public string Model { get; set; } = "gemini-3.8-flash";
        public string TurnEffort { get; set; } = "low";
        public string FeedbackEffort { get; set; } = "high";
        public int TurnMaxTokens { get; set; } = 2000;
        public int FeedbackMaxTokens { get; set; } = 8000;
        public int MaxGuardRetries { get; set; } = 2;
        public int TurnTimeoutSeconds { get; set; } = 20;
        public string Language { get; set; } = "it";
        /// <summary>Modello per trascrivere le risposte a voce; vuoto = lo stesso di Model.</summary>
        public string TranscriptionModel { get; set; } = "";
        public string TranscriptionEffort { get; set; } = "low";
        public int TranscriptionMaxTokens { get; set; } = 4000;
        public int TranscriptionTimeoutSeconds { get; set; } = 40;
        /// <summary>
        /// Modelli Gemini per la voce del recruiter, in ordine: quando uno finisce la quota del giorno
        /// si passa al successivo. Vuoto = si usa TtsModel; vuoti entrambi = voce di Windows.
        /// </summary>
        public List<string> TtsModels { get; set; } = new List<string>();
        /// <summary>Modello singolo (compatibilità con la configurazione precedente a tts_models).</summary>
        public string TtsModel { get; set; } = "";

        /// <summary>I modelli della voce da usare: tts_models, oppure tts_model, oppure nessuno.</summary>
        public List<string> EffectiveTtsModels()
        {
            var models = (TtsModels ?? new List<string>()).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();
            if (models.Count == 0 && !string.IsNullOrWhiteSpace(TtsModel)) models.Add(TtsModel.Trim());
            return models;
        }
        /// <summary>Voce predefinita di Gemini, es. Sulafat.</summary>
        public string TtsVoice { get; set; } = "Sulafat";
        public int TtsTimeoutSeconds { get; set; } = 60;
    }

    /// <summary>Una voce di harness/config/phases.yaml</summary>
    public class PhaseConfig
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Goal { get; set; } = "";
        public int MinQuestions { get; set; } = 1;
        public int MaxQuestions { get; set; } = 2;
        public string Prompt { get; set; } = "";
        public string DefaultEmotion { get; set; } = "neutral";
        public string FallbackSpeech { get; set; } = "";
        /// <summary>
        /// Se true, la harness indica a ogni battuta quale punto debole riprendere
        /// (dal più recente), invece di lasciare la scelta al modello.
        /// </summary>
        public bool FocusWeakPoints { get; set; }
    }

    public class PhasesFile
    {
        public List<PhaseConfig> Phases { get; set; } = new List<PhaseConfig>();
    }

    public class RecruiterPersona
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Role { get; set; } = "";
        public string Sector { get; set; } = "";
        public string Style { get; set; } = "";
        public List<string> Focus { get; set; } = new List<string>();
    }

    public class DifficultyLevel
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public double QuestionMultiplier { get; set; } = 1.0;
        public string Behavior { get; set; } = "";
    }

    /// <summary>harness/config/recruiters.yaml</summary>
    public class RecruitersFile
    {
        public List<RecruiterPersona> Personas { get; set; } = new List<RecruiterPersona>();
        public List<DifficultyLevel> DifficultyLevels { get; set; } = new List<DifficultyLevel>();
    }

    public class EvaluationCriterion
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public double Weight { get; set; }
        public string Description { get; set; } = "";
        public Dictionary<int, string> Levels { get; set; } = new Dictionary<int, string>();
    }

    /// <summary>harness/config/evaluation.yaml</summary>
    public class EvaluationGrid
    {
        public Dictionary<int, string> Scale { get; set; } = new Dictionary<int, string>();
        public List<EvaluationCriterion> Criteria { get; set; } = new List<EvaluationCriterion>();
    }

    public class ForbiddenTopic
    {
        public string Id { get; set; } = "";
        public List<string> Patterns { get; set; } = new List<string>();
    }

    public class PiiRule
    {
        public string Id { get; set; } = "";
        public string Pattern { get; set; } = "";
        public string Replacement { get; set; } = "";
    }

    /// <summary>harness/config/guardrails.yaml</summary>
    public class GuardrailsConfig
    {
        public int MaxSpeechWords { get; set; } = 60;
        public int MaxQuestionsPerTurn { get; set; } = 1;
        public List<string> RoleBreakPhrases { get; set; } = new List<string>();
        public List<ForbiddenTopic> ForbiddenTopics { get; set; } = new List<ForbiddenTopic>();
        public List<PiiRule> PiiRedaction { get; set; } = new List<PiiRule>();
        public string FallbackSpeech { get; set; } = "Scusami, puoi dirmi qualcosa in più su quello che hai appena detto?";
    }

    /// <summary>harness/data/students/*.yaml</summary>
    public class StudentProfile
    {
        public string Id { get; set; } = "";
        public string FirstName { get; set; } = "";
        public string Course { get; set; } = "";
        public string Cv { get; set; } = "";
    }

    /// <summary>harness/data/positions/*.yaml</summary>
    public class JobPosition
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Company { get; set; } = "";
        public string Sector { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>Profilo di esempio (data/students) proposto dal menu e usato nei controlli per questo percorso.</summary>
        public string ExampleStudent { get; set; } = "";
    }
}
