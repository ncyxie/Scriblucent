using Scriblucent.Animations;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Scriblucent.Controls;

namespace Scriblucent.Views
{
    public partial class QuizStartOptionsDialog : DialogWindow
    {
        private const int MaxCustomTimeLimitMinutes = 1440;


        public int TimeLimitSeconds { get; private set; }
        public int PassingScorePercent { get; private set; }
        public bool ShuffleQuestions { get; private set; }
        public bool ShuffleOptions { get; private set; }
        public bool PartialCreditMultipleChoice { get; private set; }
        public bool ExamMode { get; private set; }
        public bool ShowAnswers { get; private set; }

        public QuizStartOptionsDialog(
            int? initialTimeLimitSeconds,
            int initialPassingScorePercent,
            bool initialShuffleQuestions = false,
            bool initialShuffleOptions = false,
            bool initialPartialCredit = false,
            bool initialExamMode = false,
            bool initialShowAnswers = false)
        {
            InitializeComponent();

            SelectTimeLimit(initialTimeLimitSeconds.GetValueOrDefault());
            PassingScorePercent = Math.Clamp(initialPassingScorePercent, 0, 100);
            foreach (var percent in Enumerable.Range(0, 21).Select(step => step * 5).Append(PassingScorePercent).Distinct().Order())
                PassingScoreBox.Items.Add(new ComboBoxItem { Tag = percent, Content = $"{percent}%", IsSelected = percent == PassingScorePercent });

            ShuffleQuestionsCheckBox.IsChecked = initialShuffleQuestions;
            ShuffleOptionsCheckBox.IsChecked = initialShuffleOptions;
            PartialCreditCheckBox.IsChecked = initialPartialCredit;
            ExamModeCheckBox.IsChecked = initialExamMode;
            ShowAnswersCheckBox.IsChecked = initialShowAnswers;
        }

        private void SelectTimeLimit(int seconds)
        {
            var normalized = seconds switch
            {
                60 or 300 or 600 or 900 or 1800 => seconds,
                _ => 0
            };

            if (seconds > 0 && normalized == 0)
            {
                foreach (var item in TimeLimitComboBox.Items.OfType<ComboBoxItem>())
                {
                    if (string.Equals(item.Tag?.ToString(), "custom", StringComparison.Ordinal))
                    {
                        TimeLimitComboBox.SelectedItem = item;
                        CustomTimeTextBox.Text = Math.Clamp((int)Math.Ceiling(seconds / 60.0), 1, MaxCustomTimeLimitMinutes)
                            .ToString(CultureInfo.InvariantCulture);
                        return;
                    }
                }
            }

            foreach (var item in TimeLimitComboBox.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag?.ToString() == normalized.ToString(CultureInfo.InvariantCulture))
                {
                    TimeLimitComboBox.SelectedItem = item;
                    return;
                }
            }

            TimeLimitComboBox.SelectedIndex = 0;
        }

        private void TimeLimitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var isCustom = TimeLimitComboBox.SelectedItem is ComboBoxItem item
                && string.Equals(item.Tag?.ToString(), "custom", StringComparison.Ordinal);

            CustomTimeHost.ChangeContent(() => CustomTimePanel.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed);
            TimeValidationText.Hide();

            if (isCustom && string.IsNullOrWhiteSpace(CustomTimeTextBox.Text))
                CustomTimeTextBox.Text = "20";
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (TryCommitValues()) Leave(true);
        }

        private bool TryCommitValues()
        {
            PassingScorePercent = (int)((ComboBoxItem)PassingScoreBox.SelectedItem).Tag;
            ShuffleQuestions = ShuffleQuestionsCheckBox.IsChecked == true;
            ShuffleOptions = ShuffleOptionsCheckBox.IsChecked == true;
            PartialCreditMultipleChoice = PartialCreditCheckBox.IsChecked == true;
            ExamMode = ExamModeCheckBox.IsChecked == true;
            ShowAnswers = ShowAnswersCheckBox.IsChecked == true;

            if (TimeLimitComboBox.SelectedItem is ComboBoxItem { Tag: string tag }
                && string.Equals(tag, "custom", StringComparison.Ordinal))
            {
                if (!int.TryParse(CustomTimeTextBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var customMinutes)
                    || customMinutes <= 0
                    || customMinutes > MaxCustomTimeLimitMinutes)
                {
                    TimeValidationText.IsError = true;
                    CustomTimeTextBox.Focus();
                    CustomTimeTextBox.SelectAll();
                    return false;
                }

                TimeValidationText.Hide();
                TimeLimitSeconds = customMinutes * 60;
            }
            else if (TimeLimitComboBox.SelectedItem is ComboBoxItem { Tag: string presetTag }
                && int.TryParse(presetTag, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            {
                TimeLimitSeconds = seconds;
            }
            else
            {
                TimeLimitSeconds = 0;
            }

            return true;
        }

        private void NumberTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = e.Text.Any(ch => !char.IsDigit(ch));
        }

        private void NumberTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space)
                e.Handled = true;
        }

    }
}
