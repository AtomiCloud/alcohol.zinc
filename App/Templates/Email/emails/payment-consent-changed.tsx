import { Link } from '@react-email/components';
import { EmailLayout } from './lib/layout';
import { Headline, Lead, Paragraph } from './lib/typography';
import { ReceiptCard } from './lib/receipt-card';
import { CallToAction } from './lib/call-to-action';

interface PaymentConsentChangedEmailProps {
  baseUrl: string;
  userName: string;
  supportEmail: string;
  /** composed in C#: "Payment method linked" | "Payment method unlinked" */
  changeSummary: string;
  /** "Habit stakes" | "Subscription" */
  purpose: string;
  changeDate: string;
}

export const PaymentConsentChangedEmail = ({
  baseUrl = '{{ baseUrl }}',
  userName = '{{ userName }}',
  supportEmail = '{{ supportEmail }}',
  changeSummary = '{{ changeSummary }}',
  purpose = '{{ purpose }}',
  changeDate = '{{ changeDate }}',
}: PaymentConsentChangedEmailProps) => {
  return (
    <EmailLayout
      baseUrl={baseUrl}
      supportEmail={supportEmail}
      subject="Your LazyTax payment method changed"
      previewText={`${changeSummary} on ${changeDate}. Not you? Email us.`}
    >
      <Headline>{changeSummary}</Headline>
      <Lead>Hi {userName}, your payment settings changed. If this was you, you&apos;re all set.</Lead>
      <ReceiptCard
        baseUrl={baseUrl}
        wisp="search"
        rows={[
          { label: 'Change', value: changeSummary },
          { label: 'Used for', value: purpose },
          { label: 'Date', value: changeDate },
        ]}
      />
      <CallToAction buttonText="Manage billing" buttonUrl={`${baseUrl}/billing`} />
      <Paragraph>
        <b>Not you?</b> Email us right away at{' '}
        <Link href={`mailto:${supportEmail}`} className="text-link underline">
          {supportEmail}
        </Link>
        .
      </Paragraph>
      <Paragraph>
        <b>When do we charge a card?</b> Only when you miss a staked habit, or for a plan you picked.
      </Paragraph>
    </EmailLayout>
  );
};

PaymentConsentChangedEmail.PreviewProps = {
  baseUrl: 'https://lazytax.club',
  userName: 'Sarah',
  supportEmail: 'support@lazytax.club',
  changeSummary: 'Payment method linked',
  purpose: 'Habit stakes',
  changeDate: '12 July 2026',
} as PaymentConsentChangedEmailProps;

export default PaymentConsentChangedEmail;
