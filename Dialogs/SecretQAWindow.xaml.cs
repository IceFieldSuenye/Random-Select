using System;
using System.Windows;

namespace RandomDrawer
{
    public partial class SecretQAWindow : FloatingDialogBase
    {
        private readonly string _correctAnswer;

        public SecretQAWindow(string question, string correctAnswer)
        {
            InitializeComponent();

            TxtQuestion.Text = string.IsNullOrWhiteSpace(question) ? LocalizationService.Get("SecretQA.NoQuestion") : question;
            _correctAnswer = (correctAnswer ?? "").Trim();

            Loaded += (s, e) => TxtAnswer.Focus();
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            string userAnswer = (TxtAnswer.Text ?? "").Trim();

            if (string.IsNullOrEmpty(userAnswer))
            {
                CustomMessageBox.Show(OwnerWindow, LocalizationService.Get("SecretQA.EmptyAnswer"), LocalizationService.Get("Dialogs.Common.Title.Info"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtAnswer.Focus();
                return;
            }

            if (string.Equals(userAnswer, _correctAnswer, StringComparison.OrdinalIgnoreCase))
            {
                DialogResult = true;
            }
            else
            {
                CustomMessageBox.Show(OwnerWindow, LocalizationService.Get("SecretQA.WrongAnswer"), LocalizationService.Get("SecretQA.FailedTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtAnswer.SelectAll();
                TxtAnswer.Focus();
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}