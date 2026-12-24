import { EmailLayout } from './lib/layout';
import { Headline, Lead, Paragraph } from './lib/typography';
import { ReceiptCard } from './lib/receipt-card';
import { CallToAction } from './lib/call-to-action';

interface SubscriptionCancelledEmailProps {
  baseUrl: string;
  userName: string;
  supportEmail: string;
  /** composed in C#: "Pro → Free", "Ultimate → Pro", "Pro ended (payment not collected)" … */
  changeSummary: string;
  effectiveDate: string;
}

export const SubscriptionCancelledEmail = ({
  baseUrl = '{{ baseUrl }}',
  userName = '{{ userName }}',
  supportEmail = '{{ supportEmail }}',
  changeSummary = '{{ changeSummary }}',
  effectiveDate = '{{ effectiveDate }}',
}: SubscriptionCancelledEmailProps) => {
  return (
    <EmailLayout
      baseUrl={baseUrl}
      supportEmail={supportEmail}
      subject="Your LazyTax plan change"
      previewText={`${changeSummary}. Date: ${effectiveDate}.`}
    >
      <Headline>Your plan change</Headline>
      <Lead>Hi {userName}, here is what changes and when.</Lead>
      <ReceiptCard
        baseUrl={baseUrl}
        wisp="nap"
        rows={[
          { label: 'Change', value: changeSummary },
          { label: 'Date', value: effectiveDate },
          { label: 'Refunds', value: 'No partial refunds' },
        ]}
      />
      <CallToAction buttonText="Manage your plan" buttonUrl={`${baseUrl}/billing`} />
      <Paragraph>Your history stays safe. Habits over your new plan&apos;s limit will pause.</Paragraph>
      <Paragraph>
        <b>Changed your mind?</b> You can pick a plan again any time.
      </Paragraph>
    </EmailLayout>
  );
};

SubscriptionCancelledEmail.PreviewProps = {
  baseUrl: 'https://lazytax.club',
  userName: 'Sarah',
  supportEmail: 'support@lazytax.club',
  changeSummary: 'Pro → Free',
  effectiveDate: '12 August 2026',
} as SubscriptionCancelledEmailProps;

export default SubscriptionCancelledEmail;
