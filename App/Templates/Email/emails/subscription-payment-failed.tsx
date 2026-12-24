import { EmailLayout } from './lib/layout';
import { Headline, Lead, Paragraph } from './lib/typography';
import { ReceiptCard } from './lib/receipt-card';
import { CallToAction } from './lib/call-to-action';

interface SubscriptionPaymentFailedEmailProps {
  baseUrl: string;
  userName: string;
  supportEmail: string;
  tier: string;
  amount: string;
  graceEndsDate: string;
}

export const SubscriptionPaymentFailedEmail = ({
  baseUrl = '{{ baseUrl }}',
  userName = '{{ userName }}',
  supportEmail = '{{ supportEmail }}',
  tier = '{{ tier }}',
  amount = '{{ amount }}',
  graceEndsDate = '{{ graceEndsDate }}',
}: SubscriptionPaymentFailedEmailProps) => {
  return (
    <EmailLayout
      baseUrl={baseUrl}
      supportEmail={supportEmail}
      subject="Your LazyTax plan payment didn't go through"
      previewText={`You still have ${tier} for now. Please fix this by ${graceEndsDate}.`}
    >
      <Headline>Your plan payment didn&apos;t go through</Headline>
      <Lead>
        Hi {userName}, we couldn&apos;t renew your {tier} plan. You still have {tier} for now.
      </Lead>
      <ReceiptCard
        baseUrl={baseUrl}
        wisp="puzzled"
        amount={amount}
        amountLabel="Amount due"
        rows={[
          { label: 'Plan', value: tier },
          { label: 'Fix it by', value: graceEndsDate },
          { label: 'Status', value: 'We try again every day' },
        ]}
      />
      <CallToAction buttonText="Update payment method" buttonUrl={`${baseUrl}/billing`} />
      <Paragraph>
        <b>What happens next?</b> If we can&apos;t take the payment by {graceEndsDate}, you move to the Free plan.
      </Paragraph>
      <Paragraph>Your history stays safe. Habits over the Free plan limit will pause.</Paragraph>
    </EmailLayout>
  );
};

SubscriptionPaymentFailedEmail.PreviewProps = {
  baseUrl: 'https://lazytax.club',
  userName: 'Sarah',
  supportEmail: 'support@lazytax.club',
  tier: 'Pro',
  amount: '$4.99',
  graceEndsDate: '19 July 2026',
} as SubscriptionPaymentFailedEmailProps;

export default SubscriptionPaymentFailedEmail;
