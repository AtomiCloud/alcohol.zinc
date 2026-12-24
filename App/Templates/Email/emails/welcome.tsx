import { EmailLayout } from './lib/layout';
import { Headline, Lead, Paragraph } from './lib/typography';
import { ReceiptCard } from './lib/receipt-card';
import { CallToAction } from './lib/call-to-action';

interface WelcomeEmailProps {
  baseUrl: string;
  userName: string;
  supportEmail: string;
}

export const WelcomeEmail = ({
  baseUrl = '{{ baseUrl }}',
  userName = '{{ userName }}',
  supportEmail = '{{ supportEmail }}',
}: WelcomeEmailProps) => {
  return (
    <EmailLayout
      baseUrl={baseUrl}
      supportEmail={supportEmail}
      subject="Welcome to LazyTax. Start with one tiny habit."
      previewText="Prove it. Stake it. Stick to it. Start with one tiny habit."
    >
      <Headline>Welcome to LazyTax</Headline>
      <Lead>Hi {userName}, we&apos;re glad you&apos;re here. Prove it. Stake it. Stick to it.</Lead>
      <ReceiptCard
        baseUrl={baseUrl}
        wisp="wave"
        rows={[
          { label: 'Step 1', value: 'Pick one tiny habit' },
          { label: 'Step 2', value: 'Add a stake, if you want' },
          { label: 'Step 3', value: 'Check in when you do it' },
        ]}
      />
      <CallToAction buttonText="Start your first habit" buttonUrl={`${baseUrl}/app`} />
      <Paragraph>
        <b>What is a stake?</b> It is money you pay if you miss your habit. You choose the amount. You can also skip it.
      </Paragraph>
      <Paragraph>
        <b>Our tip:</b> start tiny. Try &quot;put on gym clothes&quot;, not &quot;go to the gym&quot;.
      </Paragraph>
    </EmailLayout>
  );
};

WelcomeEmail.PreviewProps = {
  baseUrl: 'https://lazytax.club',
  userName: 'Sarah',
  supportEmail: 'support@lazytax.club',
} as WelcomeEmailProps;

export default WelcomeEmail;
