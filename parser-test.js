const fs=require("node:fs"), assert=require("node:assert");
const expr=fs.readFileSync(process.argv[2],"utf8").split('const string ReadText = """')[1].split('"""')[0];
const evaluate=new Function('location','document','return '+expr.trim());
const read=(url, dom, org="Example Labs")=>evaluate(url,dom)(org);
const page={origin:"https://platform.openai.com",pathname:"/settings/organization/billing/overview"};
const node=(innerText,extras={})=>({innerText,getClientRects:()=>[{}],...extras});
function doc(org="Example Labs",balance="42,50\u00a0$",title="API credit balance",visible=true) {
 const header=node(title,{parentElement:{nextElementSibling:node(balance+"\nView spend",{getClientRects:()=>visible?[{}]:[]})}});
 return {querySelectorAll:sel=>sel==='button'?[node("E\n"+org+"\nOrganization")]:[node("Spent $10"),header]};
}
assert.equal(read(page,doc()),"42,50\u00a0$");
assert.equal(read(page,doc("Example Labs US")),"org");
assert.equal(read(page,doc("Example Labs","$0.00")),"$0.00");
assert.equal(read(page,doc("Example Labs","$0.00","Spend")),"amount");
assert.equal(read(page,doc("Example Labs","$0.00","API credit balance",false)),"amount");
assert.equal(read({...page,origin:"https://example.org"},doc()),"page");
assert.equal(read({...page,pathname:"/usage"},doc()),"page");
assert.equal(read(page,doc(),""),"org");
const quoted='Example "A" & Co';
assert.equal(read(page,doc(quoted,'$12.34'),quoted),'$12.34');
assert.equal(read(page,doc(quoted,'$12.34'),"Example"),"org");
console.log("10/10 tests passed on simulated DOM fragments");
